using System.Globalization;
using Snet.Deploy;
using Snet.Core.handler;
using Snet.Model.@enum;

/// <summary>验证发布程序集中的双语资源、后台取词和语言切换时不变的业务数据。</summary>
internal static class LocalizationChecks
{
    /// <summary>只切换进程内语言，不修改 Windows 或用户工作区配置。</summary>
    /// <param name="check">检查失败时抛出异常的断言。</param>
    internal static void Run(Action<bool, string> check)
    {
        var manager = Language.ResourceManager;
        var neutral = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false);
        var english = manager.GetResourceSet(CultureInfo.GetCultureInfo("en"), true, false);
        check(neutral != null && english != null && !ReferenceEquals(neutral, english),
            "Both neutral and English dictionaries are embedded without relying on fallback");
        var previous = LanguageHandler.GetLanguage();
        var host = new Target { Name = "用户 01 {0}", State = TargetState.Connected, Report = "已连接\nserver {1}" };
        var release = new ReleaseRecord(true, "releases/demo", "");
        try
        {
            LanguageHandler.SetLanguage(LanguageType.zh);
            var commands = QuickCommandStore.Defaults();
            var original = commands.Commands[0];
            var title = release.Label;
            check(original.Name == "系统版本" && host.State.Text() == "已连接" &&
                App.Format("MonitorFormat", 3) == "监控节点 03", "Default labels, status and numeric formatting");
            LanguageHandler.SetLanguage(LanguageType.en);
            var translated = commands.Relocalize();
            var localized = translated.Commands[0];
            check(localized.Name == "OS release" && localized.Command == original.Command &&
                localized.Id == original.Id && localized.IsBuiltIn, "Command identity and trust survive language changes");
            var pending = commands.Commands.First(command => command.RequiresVersion) with { Favorite = true };
            var library = (commands with { Commands = [pending] }).Relocalize();
            var active = library.ResolvePending(pending);
            check(active is { Favorite: true } && active.Name != pending.Name && active.Command == pending.Command &&
                active.Id == pending.Id, "A pending version lookup accepts a translated built-in command");
            check((library with { Commands = [] }).ResolvePending(pending) == null &&
                (library with { Commands = [library.Commands[0] with { Command = "changed" }] }).ResolvePending(pending) == null &&
                (library with { Commands = [library.Commands[0] with { RequiresAdmin = true }] }).ResolvePending(pending) == null,
                "Deletion, script edits and privilege changes still invalidate pending commands");
            check(host.Name == "用户 01 {0}" && host.State.Text() == "Online" && host.Report == "已连接\nserver {1}" &&
                release.Label != title && release.Number == "Unknown version", "Refresh labels but preserve names, data and diagnostics");
            check(App.Format("MonitorFormat", 3) == "Monitor 03" && DeploymentLog.Server(host.Name).Contains(host.Name),
                "Localized dynamic templates preserve literal braces in arguments");
            Parallel.For(0, 512, _ =>
            {
                if (App.Translate("批量操作") != "Batch actions" || TargetState.Connected.Text() != "Online")
                    throw new InvalidOperationException("Background resource lookup");
            });
            check(Enum.GetValues<TargetState>().All(state => !string.IsNullOrWhiteSpace(state.Text())),
                "Every server state has a resource-backed label");
        }
        finally { LanguageHandler.SetLanguage(previous); }
    }
}
