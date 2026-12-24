using FreneticUtilities.FreneticExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Core;
using SwarmUI.Text2Image;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.Diagnostics;
using System.IO;

namespace Lightkuro.Extensions;

/// <summary>Keeps the SwarmUI output folder inside a VeraCrypt container, which is unlocked and locked from a web page.
/// <para>The output path setting itself decides whether the vault is on. While the vault is locked that path cannot be created by anything, so files are never saved unencrypted by accident.</para></summary>
public class OutputVaultExtension : Extension
{
    /// <summary>Web route of the unlock page.</summary>
    public const string PagePath = "/OutputVault";

    /// <summary>Folder inside the encrypted volume that holds the output files.</summary>
    public const string VaultFolderName = "SwarmOutput";

    /// <summary>File placed in the (Linux) mount folder while nothing is mounted there. A mounted volume hides it.</summary>
    public const string NotMountedMarker = "LOCKED - the vault is not mounted.txt";

    /// <summary>Longest time to wait for VeraCrypt. A wrong password is slow, because every key derivation method gets tried.</summary>
    public static TimeSpan VeraCryptTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Permission to see and control the vault.</summary>
    public static PermInfo PermControlVault = Permissions.Register(new("control_output_vault", "Control Output Vault", "Allows the user to set up, unlock, lock, and turn off the encrypted output vault.", PermissionDefault.ADMINS, Permissions.GroupAdmin, PermSafetyLevel.POWERFUL));

    /// <summary>Full path of the VeraCrypt container file.</summary>
    public static string Container = "";

    /// <summary>Drive letter the container is mounted as. Only used on Windows.</summary>
    public static string DriveLetter = "V";

    /// <summary>The output path setting from before the vault was turned on, restored when it is turned off.</summary>
    public static string PreviousOutputPath = "Output";

    /// <summary>Only one vault operation may run at a time.</summary>
    public static SemaphoreSlim OperationLock = new(1, 1);

    /// <summary>True while the vault is being locked, to refuse new generations.</summary>
    public static volatile bool IsLocking = false;

    /// <summary>True if the last dismount removed the folder but VeraCrypt still holds the container open. That must not be reported as locked.</summary>
    public static volatile bool IsHalfClosed = false;

    /// <summary>Folder for this extension's own files. Contains nothing private.</summary>
    public static string DataFolder => Path.GetFullPath($"{Program.DataDir}/OutputVault").Replace('\\', '/');

    /// <summary>Root of the encrypted volume while it is mounted.</summary>
    public static string VolumeRoot => OperatingSystem.IsWindows() ? $"{DriveLetter}:/" : $"{DataFolder}/volume";

    /// <summary>The output path used while the vault is on.
    /// <para>On Linux this is a link to a folder that only exists inside the volume. A dangling link cannot be created as a folder, so writing to it fails while the vault is locked. On Windows the missing drive has the same effect.</para></summary>
    public static string VaultOutputPath => OperatingSystem.IsWindows() ? $"{DriveLetter}:/{VaultFolderName}" : $"{DataFolder}/output";

    /// <summary>Whether SwarmUI is set to save into the vault.</summary>
    public static bool IsOn => Program.ServerSettings.Paths.OutputPath.Replace('\\', '/').TrimEnd('/').Equals(VaultOutputPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a volume is mounted at <see cref="VolumeRoot"/>.</summary>
    public static bool IsMounted => Directory.Exists(VolumeRoot) && (OperatingSystem.IsWindows() || !File.Exists($"{VolumeRoot}/{NotMountedMarker}"));

    /// <summary>Whether the vault's output folder can be used right now.</summary>
    public static bool IsUnlocked => IsMounted && Directory.Exists(VaultOutputPath);

    /// <summary>Whether VeraCrypt might still hold the container open.
    /// <para>VeraCrypt for Linux closes a container in two steps. If the second one fails, the folder is gone but the decrypted device is not, so there only VeraCrypt itself can tell.</para></summary>
    public static bool MayBeOpen => IsUnlocked || !OperatingSystem.IsWindows();

    /// <inheritdoc/>
    public override void OnInit()
    {
        LoadConfig();
        if (IsOn)
        {
            try
            {
                PrepareFolders();
            }
            catch (Exception ex)
            {
                Logs.Error($"Output Vault: {ex.ReadableString()}");
            }
            Logs.Init($"Output Vault is on and {(IsUnlocked ? "unlocked" : "locked")}. Control it at {PagePath}");
        }
        ScriptFiles.Add("Assets/output_vault.js");
        T2IEngine.PreGenerateEvent += RefuseWhileLocked;
        API.RegisterAPICall(OutputVaultStatus, false, PermControlVault);
        API.RegisterAPICall(OutputVaultUnlock, true, PermControlVault);
        API.RegisterAPICall(OutputVaultLock, true, PermControlVault);
        API.RegisterAPICall(OutputVaultTurnOff, true, PermControlVault);
    }

    /// <inheritdoc/>
    public override void OnPreLaunch()
    {
        string page = File.ReadAllText($"{FilePath}Assets/output_vault.html");
        WebServer.WebApp.MapGet(PagePath, () => Results.Content(page, "text/html"));
    }

    /// <inheritdoc/>
    public override void OnShutdown()
    {
        T2IEngine.PreGenerateEvent -= RefuseWhileLocked;
        if (!IsOn || !MayBeOpen)
        {
            return;
        }
        try
        {
            Logs.Info("Output Vault: making sure the vault is locked before shutdown...");
            Task.Run(() => LockVault(false)).Wait();
        }
        catch (Exception ex)
        {
            Logs.Error($"Output Vault: could not lock during shutdown, the volume is still mounted: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    /// <summary>Generation event: refuses requests whose result could not be saved because the vault is locked.</summary>
    public static void RefuseWhileLocked(T2IEngine.PreGenerationEventParams data)
    {
        if (!IsOn || (IsUnlocked && !IsLocking))
        {
            return;
        }
        T2IParamInput input = data.UserInput;
        if (input.Get(T2IParamTypes.DoNotSave, false) || !(input.SourceSession?.User.Settings.SaveFiles ?? false))
        {
            return;
        }
        throw new SwarmUserErrorException($"The output vault is locked, so this image could not be saved. Open {PagePath} on this server to unlock it, then generate again.");
    }

    /// <summary>API route: reports the current state of the vault.</summary>
    [API.APIDescription("Gets the state of the encrypted output vault.",
        """
            "state": "off", // or "locked", "unlocked"
            "windows": false,
            "veracrypt_found": true,
            "container": "/home/me/vault.hc",
            "drive_letter": "V", // only relevant on Windows
            "previous_output_path": "Output",
            "warning": null
        """)]
    public static async Task<JObject> OutputVaultStatus(Session session)
    {
        return new()
        {
            ["state"] = !IsOn ? "off" : IsUnlocked || IsHalfClosed ? "unlocked" : "locked",
            ["windows"] = OperatingSystem.IsWindows(),
            ["veracrypt_found"] = FindVeraCrypt() is not null,
            ["container"] = Container,
            ["drive_letter"] = DriveLetter,
            ["previous_output_path"] = PreviousOutputPath,
            ["warning"] = Program.ServerSettings.Metadata.ImageMetadataPerFolder ? null
                : "The server setting 'Image Metadata Per Folder' is off, so SwarmUI keeps prompts and thumbnails in its Data folder, outside the vault. Turn that setting on."
        };
    }

    /// <summary>API route: unlocks the vault, turning it on first if needed.</summary>
    [API.APIDescription("Unlocks the encrypted output vault. If the vault is off, this sets it up with the given container and turns it on.", "(same as OutputVaultStatus)")]
    public static async Task<JObject> OutputVaultUnlock(Session session,
        [API.APIParameter("The container's password.")] string password,
        [API.APIParameter("Full path of an existing VeraCrypt container file on the server. Only used if the vault is off.")] string container = "",
        [API.APIParameter("Windows only: a free drive letter to mount the container as. Only used if the vault is off.")] string drive_letter = "V")
    {
        return await RunOperation(session, async () =>
        {
            if (IsOn)
            {
                if (!IsUnlocked)
                {
                    await Mount(password);
                }
            }
            else
            {
                await TurnOn(password, container, drive_letter);
            }
            Logs.Info($"User {session.User.UserID} unlocked the output vault.");
        });
    }

    /// <summary>API route: locks the vault.</summary>
    [API.APIDescription("Locks the encrypted output vault. Fails if images are still being generated.", "(same as OutputVaultStatus)")]
    public static async Task<JObject> OutputVaultLock(Session session)
    {
        return await RunOperation(session, async () =>
        {
            if (IsOn && MayBeOpen)
            {
                await LockVault(true);
                Logs.Info($"User {session.User.UserID} locked the output vault.");
            }
        });
    }

    /// <summary>API route: locks the vault and goes back to the normal output folder.</summary>
    [API.APIDescription("Locks the encrypted output vault and returns SwarmUI to its previous, unencrypted output path. The container file is kept.", "(same as OutputVaultStatus)")]
    public static async Task<JObject> OutputVaultTurnOff(Session session)
    {
        return await RunOperation(session, async () =>
        {
            if (!IsOn)
            {
                return;
            }
            if (MayBeOpen)
            {
                await LockVault(true);
            }
            Program.ServerSettings.Paths.OutputPath = PreviousOutputPath;
            Program.SaveSettingsFile();
            Logs.Info($"User {session.User.UserID} turned off the output vault. New files are saved unencrypted in '{PreviousOutputPath}'.");
        });
    }

    /// <summary>Runs a vault operation, one at a time, and returns the resulting status or a readable error.</summary>
    public static async Task<JObject> RunOperation(Session session, Func<Task> operation)
    {
        if (!await OperationLock.WaitAsync(0))
        {
            return new() { ["error"] = "The vault is already being locked or unlocked. Wait a moment and try again." };
        }
        try
        {
            await operation();
            return await OutputVaultStatus(session);
        }
        catch (SwarmReadableErrorException ex)
        {
            return new() { ["error"] = ex.Message };
        }
        finally
        {
            OperationLock.Release();
        }
    }

    /// <summary>Mounts a container for the first time and points SwarmUI's output path into it.</summary>
    public static async Task TurnOn(string password, string container, string driveLetter)
    {
        if (Program.LockSettings)
        {
            throw new SwarmUserErrorException("SwarmUI was started with locked settings, so the output path cannot be changed.");
        }
        if (string.IsNullOrWhiteSpace(container) || !File.Exists(container))
        {
            throw new SwarmUserErrorException($"There is no container file at '{container}' on the server. Create one with VeraCrypt first, then enter its full path.");
        }
        driveLetter = (driveLetter ?? "").Trim().TrimEnd(':').ToUpperInvariant();
        if (OperatingSystem.IsWindows())
        {
            if (driveLetter.Length != 1 || driveLetter[0] < 'A' || driveLetter[0] > 'Z')
            {
                throw new SwarmUserErrorException("The drive letter must be a single letter from A to Z.");
            }
            if (Directory.Exists($"{driveLetter}:/"))
            {
                throw new SwarmUserErrorException($"Drive {driveLetter}: is already in use. Pick a free letter, or close that volume in VeraCrypt first.");
            }
            DriveLetter = driveLetter;
        }
        else if (IsMounted)
        {
            // Left open, for example if the output path was changed by hand while the vault was unlocked.
            await Dismount();
        }
        Container = Path.GetFullPath(container);
        try
        {
            await Mount(password);
        }
        catch (Exception)
        {
            LoadConfig();
            throw;
        }
        PreviousOutputPath = Program.ServerSettings.Paths.OutputPath;
        SaveConfig();
        Program.ServerSettings.Paths.OutputPath = VaultOutputPath;
        Program.SaveSettingsFile();
    }

    /// <summary>Creates the mount folder, its marker, and the output link. Does nothing on Windows, where VeraCrypt only needs a free drive letter.</summary>
    public static void PrepareFolders()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        Directory.CreateDirectory(VolumeRoot);
        if (!Directory.EnumerateFileSystemEntries(VolumeRoot).Any())
        {
            File.WriteAllText($"{VolumeRoot}/{NotMountedMarker}", "SwarmUI's encrypted output volume appears in this folder while it is unlocked. Do not delete this file or put files here.\n");
        }
        if (new DirectoryInfo(VaultOutputPath).LinkTarget is null)
        {
            if (Directory.Exists(VaultOutputPath) || File.Exists(VaultOutputPath))
            {
                throw new SwarmUserErrorException($"'{VaultOutputPath}' should be a link made by this extension, but something else is there. Move it somewhere else and try again.");
            }
            Directory.CreateSymbolicLink(VaultOutputPath, $"volume/{VaultFolderName}");
        }
    }

    /// <summary>Mounts the container and makes sure its output folder exists and is writable. Throws a readable error if it could not be opened.</summary>
    public static async Task Mount(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Contains('\n') || password.Contains('\r'))
        {
            throw new SwarmUserErrorException("Enter the container's password.");
        }
        if (!File.Exists(Container))
        {
            throw new SwarmUserErrorException($"The container file '{Container}' is missing.");
        }
        PrepareFolders();
        int exitCode;
        string output;
        if (OperatingSystem.IsWindows())
        {
            if (password.StartsWith('/'))
            {
                throw new SwarmUserErrorException("VeraCrypt for Windows cannot accept a password that starts with '/' from another program. Change the container's password in VeraCrypt.");
            }
            // VeraCrypt for Windows has no way to read the password from standard input.
            (exitCode, output) = await RunVeraCrypt(null, "/volume", Container, "/letter", DriveLetter, "/password", password, "/cache", "n", "/history", "n", "/quit", "/silent");
        }
        else
        {
            string[] args = ["--text", "--non-interactive", "--stdin", "--protect-hidden=no", "--keyfiles=", "--pim=0", Container, VolumeRoot]; // "--text" has to come first.
            (exitCode, output) = await RunVeraCrypt(password, args);
            if (output.Contains("already mounted"))
            {
                // Open in another place, or only half closed by an earlier dismount.
                await Dismount();
                (exitCode, output) = await RunVeraCrypt(password, args);
            }
            if (exitCode != 0 && output.Contains("device-mapper"))
            {
                Logs.Debug("Output Vault: this system has no kernel device-mapper (common in containers), using VeraCrypt's built-in encryption instead.");
                (exitCode, output) = await RunVeraCrypt(password, [.. args, "-m=nokernelcrypto"]);
            }
        }
        if (exitCode != 0 || !IsMounted)
        {
            Logs.Debug($"Output Vault: VeraCrypt did not mount the container (exit code {exitCode}): {output}");
            throw new SwarmUserErrorException(ExplainMountFailure(output));
        }
        try
        {
            Directory.CreateDirectory($"{VolumeRoot}/{VaultFolderName}");
            // SwarmUI only logs failed saves, so make sure here that files can really be written.
            string testFile = $"{VaultOutputPath}/.write-test";
            File.WriteAllText(testFile, "");
            File.Delete(testFile);
        }
        catch (Exception ex)
        {
            await Dismount();
            throw new SwarmUserErrorException($"The container opened, but SwarmUI may not write to it: {ex.Message} Use a container formatted as exFAT, FAT or NTFS, or give the user that runs SwarmUI access to it.");
        }
    }

    /// <summary>Turns VeraCrypt's output from a failed mount into a message for the user.</summary>
    public static string ExplainMountFailure(string output)
    {
        if (OperatingSystem.IsWindows())
        {
            return $"VeraCrypt could not open the container. The password may be wrong, drive {DriveLetter}: may be in use, or the container may already be open.";
        }
        if (output.Contains("Incorrect password"))
        {
            return "Wrong password, or the file is not a VeraCrypt container.";
        }
        if (output.Contains("sudo:"))
        {
            return "SwarmUI may not run VeraCrypt as root. Add the sudo rule from the Output Vault section of the README.";
        }
        return $"VeraCrypt could not open the container: {output}";
    }

    /// <summary>Waits for pending saves, then dismounts the volume.</summary>
    /// <param name="refuseIfGenerating">If true, throws a readable error if any generation is running.</param>
    public static async Task LockVault(bool refuseIfGenerating)
    {
        IsLocking = true;
        try
        {
            if (refuseIfGenerating && Program.Sessions.Sessions.Values.Any(s => !s.Claims.IsEmpty))
            {
                throw new SwarmUserErrorException("Images are still being generated. Wait for them or stop them, then lock the vault.");
            }
            await WaitForSaves();
            await Dismount();
        }
        finally
        {
            IsLocking = false;
        }
    }

    /// <summary>Waits until SwarmUI has written its finished images. SwarmUI does that in the background, and forgets each file about ten seconds after writing it.</summary>
    public static async Task WaitForSaves()
    {
        try
        {
            await Task.WhenAll(Session.StillSavingFiles.Values).WaitAsync(TimeSpan.FromMinutes(1));
        }
        catch (Exception ex)
        {
            Logs.Debug($"Output Vault: a pending file did not finish: {ex.Message}");
        }
        for (int i = 0; i < 60 && !Session.StillSavingFiles.IsEmpty; i++)
        {
            await Task.Delay(250);
        }
    }

    /// <summary>Dismounts the container and confirms that VeraCrypt has fully closed it. Throws a readable error if it is still in use after a few attempts.</summary>
    public static async Task Dismount()
    {
        string output = "";
        for (int i = 0; i < 6; i++)
        {
            if (i > 0)
            {
                await Task.Delay(500);
            }
            OutputMetadataTracker.Shutdown(); // Closes the per-folder thumbnail databases. SwarmUI reopens them when needed.
            (int exitCode, output) = OperatingSystem.IsWindows()
                ? await RunVeraCrypt(null, "/dismount", DriveLetter, "/quit", "/silent")
                : await RunVeraCrypt(null, "--text", "--non-interactive", "--dismount", Container);
            bool isClosed = OperatingSystem.IsWindows() || exitCode == 0 || output.Contains("No such volume is mounted");
            if (isClosed && !IsMounted)
            {
                IsHalfClosed = false;
                return;
            }
        }
        IsHalfClosed = !IsMounted;
        throw new SwarmUserErrorException($"The vault is still open, because something on the server is using a file in it. Close it and try again. {output}".Trim());
    }

    /// <summary>Gets the path of the VeraCrypt program, or null if it is not installed.</summary>
    public static string FindVeraCrypt()
    {
        string[] options = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VeraCrypt", "VeraCrypt.exe")]
            : ["/usr/bin/veracrypt", "/usr/local/bin/veracrypt"];
        return options.FirstOrDefault(File.Exists);
    }

    /// <summary>Runs VeraCrypt and returns its exit code and what it printed. Never logs the arguments, as they can contain the password on Windows.</summary>
    /// <param name="input">A line to send to standard input, or null for none.</param>
    /// <param name="args">Command line arguments.</param>
    public static async Task<(int, string)> RunVeraCrypt(string input, params string[] args)
    {
        string program = FindVeraCrypt() ?? throw new SwarmUserErrorException("VeraCrypt is not installed on the server. Get it from https://veracrypt.io");
        ProcessStartInfo start = new()
        {
            FileName = program,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (!OperatingSystem.IsWindows())
        {
            start.Environment["LC_ALL"] = "C.UTF-8"; // Without a UTF-8 locale, VeraCrypt misreads passwords that contain non-English letters.
            if (!Environment.IsPrivilegedProcess)
            {
                start.FileName = "sudo";
                start.ArgumentList.Add("-n");
                start.ArgumentList.Add(program);
            }
        }
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process process = Process.Start(start);
        Task<string> stdOut = process.StandardOutput.ReadToEndAsync(), stdErr = process.StandardError.ReadToEndAsync();
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteAsync($"{input}\n");
            }
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It exited without reading the input. Its output says why.
        }
        using CancellationTokenSource timeout = new(VeraCryptTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, $"{await stdOut.WaitAsync(timeout.Token)}\n{await stdErr.WaitAsync(timeout.Token)}".Trim());
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(true);
            }
            catch (Exception ex)
            {
                Logs.Debug($"Output Vault: could not stop VeraCrypt: {ex.Message}");
            }
            throw new SwarmUserErrorException("VeraCrypt did not answer in time.");
        }
    }

    /// <summary>Reads this extension's saved values, if there are any.</summary>
    public static void LoadConfig()
    {
        string path = $"{DataFolder}/config.json";
        JObject config = File.Exists(path) ? File.ReadAllText(path).ParseToJson() : [];
        Container = $"{config["container"]}";
        DriveLetter = $"{config["drive_letter"] ?? "V"}";
        PreviousOutputPath = $"{config["previous_output_path"] ?? "Output"}";
    }

    /// <summary>Saves this extension's values. The password is never stored.</summary>
    public static void SaveConfig()
    {
        Directory.CreateDirectory(DataFolder);
        JObject config = new()
        {
            ["container"] = Container,
            ["drive_letter"] = DriveLetter,
            ["previous_output_path"] = PreviousOutputPath
        };
        File.WriteAllText($"{DataFolder}/config.json", config.ToString());
    }
}
