/** Adds an entry to the Tools list of the classic SwarmUI page that links to the vault page. */
sessionReadyCallbacks.push(() => {
    if (!permissions.hasPermission('control_output_vault')) {
        return;
    }
    let tool = registerNewTool('output_vault', 'Output Vault');
    tool.innerHTML = `Keeps your output folder in an encrypted VeraCrypt container.<br><br><a class="basic-button" href="OutputVault" target="_blank">Open the vault page</a>`;
});
