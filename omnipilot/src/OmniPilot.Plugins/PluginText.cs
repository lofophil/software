namespace OmniPilot.Plugins;

/// <summary>插件的中英文文字。</summary>
internal static class PluginText
{
    private static readonly (string Key, string Zh, string En)[] All =
    [
        ("plug.title", "插件", "Plugins"), ("plug.installed", "已安装", "Installed"), ("plug.add", "添加插件", "Add plugin"),
        ("plug.none", "还没有插件。插件可以增加查询资料、读写文件等功能。", "No plugins yet. Plugins add functions such as looking things up or working with files."),
        ("plug.fixed", "插件固定版本，不会自动更新。", "Plugins stay on a fixed version and are never updated automatically."),

        ("plug.form.title", "添加插件", "Add a plugin"),
        ("plug.form.name", "名称", "Name"), ("plug.form.name_hint", "例如：示例笔记插件", "For example: Sample notes"),
        ("plug.form.kind", "连接方式", "Connection"), ("plug.stdio", "本机程序（stdio）", "Local program (stdio)"), ("plug.http", "网址（HTTP）", "Address (HTTP)"),
        ("plug.stdio_short", "本机程序", "Local program"), ("plug.http_short", "HTTP", "HTTP"),
        ("plug.form.command", "启动命令", "Command"), ("plug.form.command_hint", "npx -y example-files-mcp@2.1.0", "npx -y example-files-mcp@2.1.0"),
        ("plug.form.url", "网址", "Address"), ("plug.form.url_hint", "https://example.com/mcp", "https://example.com/mcp"),
        ("plug.form.secret", "不要在这里填写密钥，这里的内容会保存在本机数据库中。插件需要密钥时，按它自己的说明登录，或设置 Windows 环境变量。",
            "Do not put keys here; this text is stored in the local database. If the plugin needs a key, sign in the way its own guide describes, or set a Windows environment variable."),
        ("plug.form.run", "要读取插件的功能，需要先运行它一次。第三方程序会以你的账号权限运行，只添加你信任的来源。读取后再决定要不要安装。",
            "The plugin must run once so its functions can be read. Third-party programs run with your account's permissions, so only add sources you trust. You decide whether to install after that."),
        ("plug.form.connect", "要读取插件的功能，需要先连接一次这个网址。使用插件时，你要求处理的内容会发送到那里。",
            "The address must be contacted once to read its functions. When you use the plugin, the content you ask it to handle is sent there."),
        ("plug.form.go", "同意，运行一次并读取功能", "Allow one run and read its functions"), ("plug.form.go_http", "同意，连接并读取功能", "Allow connection and read its functions"),
        ("plug.form.working", "正在读取，第一次可能要下载几分钟…", "Reading. The first time may take a few minutes to download…"),

        ("plug.preview.title", "安装“{0}”吗？", "Install “{0}”?"), ("plug.preview.review", "“{0}”有变化，要继续使用吗？", "“{0}” has changed. Keep using it?"),
        ("plug.origin", "来源", "Source"), ("plug.version", "版本", "Version"), ("plug.license", "许可", "License"),
        ("plug.version_fixed", "{0}（固定）", "{0} (fixed)"), ("plug.unknown", "对方没有说明", "Not stated"),
        ("plug.functions", "它能使用的功能", "What it can do"), ("plug.function", "功能", "Function"),
        ("plug.readonly", "只读", "Read only"), ("plug.confirm", "每次都要你确认", "Always asks you"),
        ("plug.new", "新增或改变", "New or changed"), ("plug.removed", "不再提供：{0}", "No longer provided: {0}"),
        ("plug.warning", "这个插件是第三方程序，能以你的账号权限运行，OmniPilot 只能管住通过它提供的功能。只安装你信任的来源。",
            "This is a third-party program that runs with your account's permissions. OmniPilot can only control the functions it offers here. Install only sources you trust."),
        ("plug.warning_http", "这个插件在别人的服务器上运行，交给它的内容会离开这台电脑。只安装你信任的来源。",
            "This plugin runs on someone else's server, so content you give it leaves this computer. Install only sources you trust."),
        ("plug.default_off", "安装后默认停用，你打开开关后才能使用。", "It is off after installation. Turn on the switch to use it."),
        ("plug.cancel", "取消", "Cancel"), ("plug.install", "安装，先不启用", "Install, keep it off"), ("plug.accept", "同意，继续使用", "Accept and keep using"),
        ("plug.keep_off", "保持停用", "Keep it off"),

        ("plug.remove", "删除插件", "Remove plugin"), ("plug.remove_ask", "删除“{0}”？", "Remove “{0}”?"),
        ("plug.remove_text", "只从 OmniPilot 中删除，不会删除电脑上的程序。", "This removes it from OmniPilot only. The program itself stays on your computer."),
        ("plug.review", "查看变化", "Review changes"), ("plug.retry", "重新连接", "Reconnect"),
        ("plug.state.off", "已停用", "Off"), ("plug.state.starting", "正在启动…", "Starting…"), ("plug.state.ready", "可以使用", "Ready"),
        ("plug.state.failed", "不能使用", "Not working"), ("plug.state.needsreview", "有变化，已停用", "Changed, turned off"),
        ("plug.enable", "启用“{0}”", "Turn on “{0}”"),

        ("plug.ask", "要让插件“{0}”执行 {1} 吗？", "Let the plugin “{0}” run {1}?"),
        ("plug.changed_title", "插件“{0}”已停用", "Plugin “{0}” was turned off"),
        ("plug.changed_text", "它的版本或功能和安装时不同。请看过变化后决定要不要继续使用。", "Its version or functions differ from when you installed it. Review the changes before using it again."),
        ("plug.changed_short", "版本或功能和安装时不同，已停用，等你重新确认。", "Its version or functions changed, so it is off until you review it."),
        ("plug.exited", "插件已退出。下次使用时会重新启动。", "The plugin exited. It restarts the next time it is used."),
        ("plug.off", "插件已停用", "The plugin is off"), ("plug.gone", "没有找到这个插件", "Plugin not found"),
        ("plug.timeout", "插件没有在规定时间内回答，不确定有没有执行", "The plugin did not answer in time. It is unknown whether the action ran"),
        ("plug.call_failed", "插件出错，不确定有没有执行：{0}", "The plugin failed. It is unknown whether the action ran: {0}"),

        ("plug.bad_name", "请填写名称，最多 40 个字。", "Enter a name of up to 40 characters."), ("plug.same_name", "已经有名为“{0}”的插件。", "A plugin named “{0}” already exists."),
        ("plug.no_command", "请填写启动命令。", "Enter the command."), ("plug.bad_url", "网址不对，要以 https:// 开头。", "The address is not valid. It must start with https://."),
        ("plug.need_https", "网络上的插件必须使用 https://。", "Plugins on the network must use https://."),
        ("plug.no_password_in_url", "网址中不能带用户名或密码。", "The address must not contain a user name or password."),
        ("plug.pin_npm", "要写明完整版本，例如 example-files-mcp@2.1.0。现在写的是“{0}”。", "State the full version, for example example-files-mcp@2.1.0. You entered “{0}”."),
        ("plug.pin_pypi", "要写明版本，例如 example-mcp==1.4.2。现在写的是“{0}”。", "State the version, for example example-mcp==1.4.2. You entered “{0}”."),
        ("plug.unsupported_runner", "不支持用这个程序启动。请用 npx、uvx，或插件程序本身的位置。", "This launcher is not supported. Use npx, uvx or the path of the plugin program."),
        ("plug.no_node", "没有找到 Node.js，不能使用 npx 启动的插件。请先安装 Node.js。", "Node.js was not found, so npx plugins cannot run. Install Node.js first."),
        ("plug.not_found", "没有找到程序“{0}”。请填写完整位置。", "“{0}” was not found. Enter its full path."), ("plug.exe_only", "只能启动 .exe 程序。", "Only .exe programs can be started."),
        ("plug.connect_failed", "不能连接插件：{0}", "The plugin could not be reached: {0}"), ("plug.no_tools", "这个插件没有提供任何功能。", "This plugin does not offer any functions."),
        ("plug.suspicious", "功能“{0}”的说明中有想指挥助手的文字，没有安装：{1}", "The description of “{0}” tries to give the assistant orders, so it was not installed: {1}"),
    ];

    public static Dictionary<string, string> Zh => All.ToDictionary(t => t.Key, t => t.Zh);
    public static Dictionary<string, string> En => All.ToDictionary(t => t.Key, t => t.En);
}
