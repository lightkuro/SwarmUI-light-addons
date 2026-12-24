# SwarmUI-light-addons

Small SwarmUI addons, installed together as one extension:

- **[Match Input Resolution](#match-input-resolution)** fits the output resolution and the input image to each other automatically, every time you generate.
- **[Output Vault](#output-vault)** keeps your output folder in an encrypted VeraCrypt container that you unlock and lock from a web page.

Both are off until you turn them on. They run on the server, so they work the same from the classic SwarmUI page, from alternative frontends such as AhaSwarm, and from the API. They were written with phone use in mind.

## Install

1. On the machine running SwarmUI, clone this repository into the extensions folder:
   ```sh
   cd SwarmUI/src/Extensions
   git clone https://github.com/lightkuro/SwarmUI-light-addons
   ```
2. Restart SwarmUI. It compiles the extension on startup.

There are no Comfy node packs and no network connections. Output Vault needs [VeraCrypt](https://veracrypt.io) installed on the same machine; Match Input Resolution needs nothing extra.

## Match Input Resolution

It adds a parameter group called **Match Input Resolution**. While the group is enabled, each generation does two things:

1. **Chooses the output size** according to the mode you pick, either from the input image or from your own Resolution settings.
2. **Crops and scales the input image to exactly that size** before it goes to the generator. The crop is taken from the center. Without this, SwarmUI stretches the image to fit, which distorts it whenever the shapes differ.

The input image is the Init Image. If there is no Init Image, the first Prompt Image is used (this covers edit models that take the image through the prompt). A Mask Image gets the same crop as the Init Image, so it stays lined up.

With no input image, or with the group disabled, nothing changes.

| Parameter | What it does |
|---|---|
| Match Resolution Mode | How the output size is chosen. See the modes below. |
| Match Resolution Max Megapixels | Only for `Image Resolution`. Larger images are scaled down to fit, keeping their shape, so a phone photo does not become a huge generation. 1 megapixel is 1024x1024; the default of 4 is 2048x2048. |
| Match Resolution Max Side Length | Optional, with its own switch. Limits the longer side of the output to this many pixels, in any mode. A larger output is scaled down to it, keeping its shape; a smaller one is left alone. Adjusts in 16-pixel steps. |

| Mode | Output size | What happens to the input image |
|---|---|---|
| `Image Resolution` (default) | The image's own pixel size, limited by Max Megapixels | Scaled only |
| `Image Aspect, Model Size` | The image's shape at the model's normal pixel count, or your Side Length if that is enabled | Scaled only |
| `Set Resolution, Crop Image` | Your own Resolution settings | Cropped to that shape, then scaled |

Sizes, including the Max Side Length you set, are rounded to a multiple the model accepts: 16 pixels for most models, 32 or 64 for some. In the first two modes this can trim a few pixels off the image's edges.

Examples, all with a 4032x3024 phone photo as the input:

| Mode | Settings | Output |
|---|---|---|
| Image Resolution | defaults | 2368x1776 (limited to 4 megapixels) |
| Image Resolution | Max Side Length 1280 | 1280x960 |
| Image Aspect, Model Size | 1024x1024 model | 1184x880 |
| Set Resolution, Crop Image | Resolution 1024x1024 | 1024x1024, from the central 3024x3024 of the photo |
| Set Resolution, Crop Image | Resolution 1024x1024, Max Side Length 512 | 512x512, same crop |

### Use

1. Open the parameters panel and find **Match Input Resolution**, just below Init Image.
2. Switch the group on and pick a mode.
3. Add an Init Image (or a Prompt Image) and generate.

The group can be saved in a preset like any other parameter. The image's metadata records the width and height that were actually used.

To use a different shape from the image, for example a tall 9:16 output from a wide photo, set that shape under Resolution and pick `Set Resolution, Crop Image`.

### Limits

- The crop is always taken from the center; there is no control to move it.
- Only the first Prompt Image is fitted; any others are left as they are.
- Raw Resolution (the advanced override used by grids) takes priority; if it is set, the size is left alone and the input image is cropped to it.
- Video and animated inputs are ignored; only still images are handled.
- `Image Aspect, Model Size` assumes 1024x1024 when the model does not report a standard resolution and Side Length is off.

## Output Vault

SwarmUI's output path is pointed into a VeraCrypt container. While it is unlocked, SwarmUI works as usual: history, thumbnails, stars, grids and videos. While it is locked, there is only one encrypted file, and SwarmUI cannot show old images or save new ones.

Encrypted with it are the images, videos, grids, and the prompts and thumbnails SwarmUI stores beside them. Do Not Save generations still work while the vault is locked, because they write no file.

It works on Windows and Linux. The Linux side was tested with VeraCrypt 1.26.29. **The Windows side was written from VeraCrypt's documentation and source code, and has not been run on a Windows machine yet.**

### Set up

1. Install VeraCrypt on the machine running SwarmUI.
2. Create a container with VeraCrypt: Create Volume, encrypted file container, standard volume. Its size is fixed, so make it big enough. Use a password only, without a keyfile or PIM. Format it as NTFS or exFAT on Windows, exFAT on Linux. On Linux without a desktop, this command does it and asks for the password (exFAT needs the `exfatprogs` package):
   ```sh
   veracrypt --text --create ~/vault.hc --size=50G --volume-type=normal --encryption=AES --hash=SHA-512 --filesystem=exFAT --pim=0 --keyfiles= --random-source=/dev/urandom
   ```
3. Linux only, unless SwarmUI runs as root: VeraCrypt needs root to mount, so allow SwarmUI's user to run it without a password prompt. Run this as that user:
   ```sh
   echo "$USER ALL=(root) NOPASSWD: /usr/bin/veracrypt" | sudo tee /etc/sudoers.d/swarmui-veracrypt
   ```
   Any program running as that user can then use VeraCrypt as root, which is enough to take over the machine. Skip the vault if you do not accept that.
4. Open `/OutputVault` on your SwarmUI address, for example `http://192.168.1.10:7801/OutputVault`. The classic page also links to it under Tools. Enter the container's full path and password, and press **Turn on and unlock**.

Images made before this stay unencrypted in the old output folder. To protect them too, unlock the vault and move the contents of the old folder into `SwarmOutput` inside the mounted container: on Windows on the drive letter you picked, on Linux in `Data/OutputVault/volume`. Deleted originals can sometimes be recovered from a disk.

### Use

- Bookmark `/OutputVault` on your phone. Unlock before generating, lock when done.
- Locking waits up to about ten seconds after a generation, until SwarmUI has finished saving. It is refused while images are still generating.
- Shutting down or restarting SwarmUI locks the vault, including after an update. Unlock it again afterwards.
- A wrong password can take up to a minute to be refused, because VeraCrypt tries every method it knows.
- **Turn off the vault** returns SwarmUI to its previous output folder. The container and everything in it are kept.

### Limits

- **If you lose the password, the images are gone.** Nothing here can recover them, and the password is never stored. Back up the container file.
- The vault protects files at rest. While it is unlocked, other programs on that machine can read them. If SwarmUI is killed or crashes, the vault stays open until you lock it or the machine restarts.
- Over plain `http://` the password crosses your network unencrypted. Use HTTPS or a VPN if you do not trust the network.
- On Windows, VeraCrypt only accepts the password on its command line, so other programs on the machine could see it for a moment while unlocking. It also cannot start with `/`.
- Not covered: images your browser has cached, SwarmUI's log files if you turned those on, presets, and the Image Edit Batcher's own output folder.
- One vault is shared by all SwarmUI users. By default only admins may control it (permission `control_output_vault`).

## Update or remove

- Update without typing anything: open the Server page, press **Check For Updates**, then **Update and Restart Server**. This works from the classic page and from AhaSwarm, and updates every installed extension that has something new.
- Update by hand: `git pull` in `SwarmUI/src/Extensions/SwarmUI-light-addons`, then restart SwarmUI.
- Remove: turn off the Output Vault first if you use it, then delete that folder and restart SwarmUI. If you removed it while the vault was on, SwarmUI fails to save rather than saving unencrypted. Set Output Path back to `Output` in the server settings to fix that.
