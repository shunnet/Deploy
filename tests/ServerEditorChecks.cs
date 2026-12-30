using Snet.Deploy;

/// <summary>离线验证编辑服务器时，表单凭据、主机信任与 SSH 会话各自的保留范围。</summary>
internal static class ServerEditorChecks
{
    /// <summary>通过实际的保存命令和本机加密往返验证，不连接任何服务器。</summary>
    /// <param name="sample">带模拟凭据和已绑定包的服务器。</param>
    /// <param name="packages">测试部署包。</param>
    /// <param name="check">离线断言。</param>
    /// <returns>保存和校验任务。</returns>
    public static async Task RunAsync(Target sample, PackageProfile[] packages, Action<bool, string> check)
    {
        var original = sample with { Key = "", SshVerified = true };
        Target? saved = null;
        var editor = new ServerEditorViewModel(original, false, packages, Save, () => null);
        editor.Connection.PortText = "2222";
        await editor.SaveCommand.ExecuteAsync(null);
        check(saved is { Port: 2222, Pin: "", SshVerified: false } && saved.Secret == original.Secret &&
            saved.SudoPassword == original.SudoPassword && saved.PackageIds.SequenceEqual(original.PackageIds),
            "Changing only the SSH port keeps both credentials and drops previous endpoint trust");
        var restored = Config.Restore(Config.Protect(saved!));
        check(restored.Port == 2222 && restored.Secret == original.Secret && restored.SudoPassword == original.SudoPassword &&
            restored.Pin == "", "Credentials saved against the new port decrypt without carrying the old host key");
        var prompt = (restored with { Host = "::1" }).HostKeyPrompt("fixture-fingerprint");
        check(prompt.Contains($"{original.User}@[::1]:2222") && prompt.Contains("SHA256:fixture-fingerprint") &&
            !prompt.Contains(original.Secret) && !prompt.Contains(original.SudoPassword), "SSH confirmation identifies the account and endpoint without secrets");

        saved = null;
        editor.Connection.Host = "other.invalid";
        editor.Connection.Secret = "";
        editor.Connection.Secret = original.Secret;
        await editor.SaveCommand.ExecuteAsync(null);
        check(saved is { Host: "other.invalid", Pin: "", SshVerified: false } && saved.Secret == original.Secret &&
            saved.SudoPassword == original.SudoPassword, "Re-entering the same password never blocks a host edit");

        saved = null;
        editor.Connection.Host = original.Host;
        editor.Connection.PortText = original.Port.ToString();
        editor.Connection.User = "other";
        editor.Connection.Secret = "new-password";
        await editor.SaveCommand.ExecuteAsync(null);
        check(saved is { User: "other", Secret: "new-password", SshVerified: false } && saved.Pin == original.Pin &&
            saved.SudoPassword == original.SudoPassword, "Changing the account retains host trust but never the old authenticated session");

        saved = null;
        editor.Connection.UsePrivateKey = true;
        editor.Connection.Key = Path.ChangeExtension(sample.Source, ".key");
        await editor.SaveCommand.ExecuteAsync(null);
        check(saved is { Secret: "", SshVerified: false } && saved.Key == editor.Connection.Key &&
            saved.SudoPassword == original.SudoPassword, "Switching to a key keeps sudo separate and excludes the hidden SSH password");
        saved = null;
        var keyEditor = new ServerEditorViewModel(original with { Key = Path.ChangeExtension(sample.Source, ".old") },
            false, packages, Save, () => null);
        keyEditor.Connection.Key = editor.Connection.Key;
        await keyEditor.SaveCommand.ExecuteAsync(null);
        check(saved is { SshVerified: false } && saved.Key == editor.Connection.Key && saved.Secret == original.Secret &&
            saved.SudoPassword == original.SudoPassword, "Changing the key path permits the same passphrase without carrying a session");
        saved = null;
        editor.Connection.UsePrivateKey = false;
        editor.Connection.Secret = "";
        editor.Connection.SudoPassword = "";
        await editor.SaveCommand.ExecuteAsync(null);
        check(saved is { Secret: "", SudoPassword: "", Key: "" } && original.Secret.Length > 0 &&
            original.SudoPassword.Length > 0 && original.SshVerified && original.Port == 22, "Explicit clearing only affects the saved draft");

        saved = null;
        var copy = new ServerEditorViewModel(original, true, packages, Save, () => null);
        await copy.SaveCommand.ExecuteAsync(null);
        check(saved is { Secret: "", SudoPassword: "", Key: "", Pin: "", SshVerified: false }, "Copying a server never copies credentials or trust");

        Task Save(Target target)
        {
            saved = target;
            return Task.CompletedTask;
        }
    }
}
