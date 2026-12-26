using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;

namespace SubtitleDisplay
{
    /// <summary>
    /// UI strings in Chinese and English. XAML uses {DynamicResource key}; code uses Loc.Get(key).
    /// Switching language replaces the merged resource dictionary, so the UI updates instantly.
    /// </summary>
    public static class Loc
    {
        public static string Current { get; private set; } = "zh";

        static readonly Dictionary<string, (string Zh, string En)> T = new()
        {
            ["Ob_Version"] = ("请在 OBS 中刷新页面", "Refresh the page in OBS"),
            ["Ob_Recheck"] = ("重新检测", "Check again"),
            ["Loading"] = ("正在启动…", "Starting…"),
            ["Ob_Refresh"] = ("刷新网卡", "Refresh adapters"),
            ["Ob_CodeNew"] = ("重新生成访问码", "Generate a new access code"),
            ["Ob_Connect"] = ("应用所选网卡", "Use selected adapter"),
            ["NewRule"] = ("请先删除旧端口的规则。", "Remove the rule for the previous port first."),
            ["On"] = ("开启", "On"),
            ["Off"] = ("关闭", "Off"),
            ["Denied"] = ("网络类别未知或不是专用网络", "Network type unknown or not private"),
            ["Private"] = ("专用网络", "Private network"),
            ["Host"] = ("服务", "Service"),
            ["CheckHint"] = ("前三项只检查这台电脑。请在 OBS 画面中确认。", "The first three checks cover this PC only. Verify the picture in OBS."),
            ["SaveError"] = ("未能保存设置。请检查配置文件和写入权限。", "Settings were not saved. Check configuration files and permissions."),
            ["Ob_RevokeUnsaved"] = ("局域网访问已关闭，但未能保存这项更改：重新启动软件后，局域网可能再次开放。请检查磁盘空间和写入权限，软件会继续尝试保存。", "Local network access is off, but this change could not be saved: after a restart it may be open again. Check disk space and write permission. The program keeps trying to save."),
            ["Os_Code"] = ("访问码无效", "Access code error"),
            ["Os_CodeLong"] = ("无法读取访问码，请重新生成。", "Cannot read the access code. Generate a new one."),
            ["Ok"] = ("确定", "OK"),
            ["Close"] = ("关闭", "Close"),
            ["Continue"] = ("继续", "Continue"),
            ["Cancel"] = ("取消", "Cancel"),
            ["Pg_Lost"] = ("字幕显示器 – 正在重连", "Subtitle Display – reconnecting"),
            ["Pg_On"] = ("字幕显示器 – 已连接", "Subtitle Display – connected"),
            ["Nt_NoStartLong"] = ("{0} 点击这里处理。", "{0} Click here to fix it."),
            ["Nt_NoStart"] = ("OBS 输出没有启动", "OBS output did not start"),
            ["Nt_NewUrlLong"] = ("这台电脑的地址变了，请在 OBS 中更换网址。点击这里查看新网址。", "This computer's address changed. Update the URL in OBS. Click here to see the new URL."),
            ["Nt_NewUrl"] = ("字幕网址已变", "Subtitle URL changed"),
            ["Tray_Obs"] = ("OBS 输出", "OBS output"),
            ["Dg_KeepRunning"] = ("继续运行", "Keep running"),
            ["Dg_ExitAnyway"] = ("仍要退出", "Exit anyway"),
            ["Dg_ExitText"] = ("退出后，OBS 和桌面上的字幕都会消失。重新打开软件后，OBS 会自动恢复。", "Subtitles in OBS and on the desktop will disappear. OBS recovers automatically when you open the app again."),
            ["Dg_ExitTitle"] = ("OBS 正在使用字幕", "OBS is using the subtitles"),
            ["Dg_FwText"] = ("会先停止局域网访问，再删除本软件添加的规则。需要管理员权限。", "Local network access stops first, then the rule added by this app is deleted. Administrator permission is needed."),
            ["Dg_CodeText"] = ("旧网址会立即失效，OBS 中的字幕会中断。更换后，请把新网址粘贴到 OBS。", "The old URL stops working at once and subtitles in OBS stop. Then paste the new URL into OBS."),
            ["Dg_PortText"] = ("更换后，必须在 OBS 中换成新网址。局域网模式下，还需要再次允许修改防火墙。", "You must then enter the new URL in OBS. In local network mode, the firewall change must be approved again."),
            ["Dg_PortBusy"] = ("端口 {0} 已被占用，请换一个", "Port {0} is in use. Choose another one."),
            ["Dg_PortRange"] = ("请输入 1024 到 49151 之间的数字", "Enter a number from 1024 to 49151"),
            ["Dg_ModeText"] = ("OBS 正在使用现在的网址。切换后，OBS 中的字幕会中断，需要在 OBS 中换成新网址。", "OBS is using the current URL. After switching, subtitles in OBS stop until you enter the new URL there."),
            ["Dg_ModeTitle"] = ("改用{0}？", "Switch to {0}?"),
            ["Lw_On"] = ("开启", "Turn on"),
            ["Lw_CopyCommand"] = ("复制命令", "Copy command"),
            ["Lw_Keep"] = ("保留规则", "Keep the rule"),
            ["Lw_LeftoverTitle"] = ("局域网访问没有开启", "Local network access was not turned on"),
            ["Lw_Leftover"] = ("防火墙规则已经添加，但后续步骤没有通过，局域网访问仍然关闭。下面这条规则还留在 Windows 中，可以现在删除，需要管理员权限。", "The firewall rule was added, but a later step failed, so local network access is still off. The rule below is still in Windows. You can delete it now; administrator permission is needed."),
            ["Lw_LeftoverGone"] = ("规则已删除，局域网访问仍然关闭。", "The rule was deleted. Local network access is still off."),
            ["Lw_LeftoverKept"] = ("本软件添加的防火墙规则仍然存在。可以点“删除防火墙规则…”删除。", "The firewall rule added by this app is still there. Use “Delete firewall rule…” to remove it."),
            ["Dg_Change"] = ("更换", "Change"),
            ["Dg_FindPort"] = ("找一个可用端口", "Find a free port"),
            ["Fx_Local"] = ("改用本机", "Use this computer"),
            ["Fx_Network"] = ("打开网络设置", "Open network settings"),
            ["Fx_Setup"] = ("重新设置…", "Set up again…"),
            ["Ob_NetworkSettingsFailed"] = ("无法打开 Windows 网络设置，请从开始菜单打开。", "Windows network settings could not be opened. Open them from the Start menu."),
            ["Nic_Down"] = ("已断开，不能使用", "disconnected, can't be used"),
            ["Nic_NoAddress"] = ("没有 IPv4 地址，不能使用", "no IPv4 address, can't be used"),
            ["Nic_Public"] = ("公用网络，不能使用", "public network, can't be used"),
            ["Os_LanAddress"] = ("局域网不可用", "LAN unavailable"),
            ["Os_LanAddressLong"] = ("局域网不可用：这台电脑上没有所选的地址，网卡可能刚断开或换了地址。", "Local network unavailable: this computer does not have the selected address. The adapter may have just disconnected or changed its address."),
            ["Lw_NotFound"] = ("还没有找到正确的规则。", "The correct rule was not found yet."),
            ["Lw_Manual"] = ("请管理员在这台电脑上，以管理员身份运行下面的命令：", "Ask an administrator to run this command as administrator on this computer:"),
            ["Lw_BlockHint"] = ("防火墙中有 {0} 条阻止规则，需要先删除。接下来会出现两次管理员提示：先删除，再添加。", "{0} blocking rule(s) must be deleted first. Windows will ask for permission twice: once to delete, once to add."),
            ["Lw_Block"] = ("Windows 正在阻止本软件", "Windows is blocking this app"),
            ["Lw_FailedHint"] = ("局域网访问仍然关闭。桌面字幕和本机网址不受影响。", "Local network access is still off. Desktop subtitles and the local URL are not affected."),
            ["Lw_Failed"] = ("没有添加防火墙规则", "The firewall rule was not added"),
            ["Lw_DoneHint"] = ("请在电脑 B 的 OBS 中使用新网址。原来的本机网址已停用。", "Use the new URL in OBS on the other computer. The previous local URL no longer works."),
            ["Lw_Done"] = ("局域网访问已开启", "Local network access is on"),
            ["Lw_Waiting"] = ("等待管理员确认…", "Waiting for administrator approval…"),
            ["Lw_RuleExists"] = ("防火墙规则已存在，不需要管理员权限。", "The firewall rule already exists. No administrator permission is needed."),
            ["Lw_Uac"] = ("点“继续”后，Windows 会询问是否允许更改。提示中的程序是 Windows 自带的 netsh，不是本软件。", "After you click Continue, Windows asks for permission. The program shown is Windows' own netsh, not this app."),
            ["Lw_Cmd"] = ("将要执行的命令", "Command to run"),
            ["Lw_Portable"] = ("便携版请放在固定的文件夹。", "Keep the portable version in one fixed folder."),
            ["Lw_Scope"] = ("仅限专用网络中的本地子网，并且要有访问码", "Private network and local subnet only, with the access code"),
            ["Lw_Intro"] = ("软件会在这台电脑上开放一个端口，让 OBS 电脑读取字幕。", "This opens one port on this computer so that the OBS computer can read the subtitles."),
            ["Lw_Title"] = ("开启局域网访问", "Allow local network access"),
            ["Cs_PresetHint"] = ("预设会同时改变桌面字幕的字号；恢复默认还会改变桌面宽度、行数和停留时间。两者都不改变 OBS 字幕的字号、宽度和位置。", "The preset also changes the desktop font size; the reset also changes the desktop width, line count and hold time. Neither changes the OBS font size, width or position."),
            ["Cs_LowContrast"] = ("在亮的画面上可能看不清，可以调高背景不透明度或加描边。", "This may be hard to read on some pictures. Increase the background opacity or add an outline."),
            ["Cs_FontLan"] = ("使用局域网时，请选两台电脑都有的字体；缺少时会改用微软雅黑，断行可能不同。", "On a local network, choose a font installed on both computers. Otherwise Microsoft YaHei is used and lines may break differently."),
            ["Cs_Shared"] = ("桌面字幕和 OBS 字幕共用，修改后两处同时改变", "Shared by desktop and OBS subtitles; changes apply to both"),
            ["Cs_Style"] = ("样式", "Style"),
            ["Cs_Content"] = ("内容", "Content"),
            ["Dk_Sample"] = ("修改字号、宽度或样式时，桌面会显示 3 秒示例文字。如果 OBS 正在采集这块屏幕，观众会看到示例文字。请在开播前修改。", "Changing the size, width or style shows sample text on the desktop for 3 seconds. If OBS is capturing this screen, viewers will see it. Make changes before going live."),
            ["Dk_PreviewHint"] = ("预览和示例文字只出现在桌面，不进入 OBS", "Previews and sample text appear on the desktop only, never in OBS"),
            ["Dk_Only"] = ("只影响桌面字幕", "Desktop only"),
            ["Dk_Group"] = ("屏幕、大小和位置", "Screen, size and position"),
            ["Dk_Hint"] = ("显示在选定的屏幕上，不影响 OBS 输出", "Shown on the selected screen; does not affect OBS output"),
            ["Os_ActiveUnknown"] = ("是否在当前画面中：未知", "In the current picture: unknown"),
            ["Os_Inactive"] = ("字幕来源不在当前画面中", "The source is not in the current picture"),
            ["Os_Active"] = ("字幕来源在当前画面中", "The source is in the current picture"),
            ["Os_From"] = ("来自 {0}", "From {0}"),
            ["Os_BadCode"] = ("{0} 使用了错误的访问码（{1}）。如果是您的 OBS，请重新复制网址。", "{0} used a wrong access code ({1}). If that is your OBS, copy the URL again."),
            ["Os_FailLong"] = ("OBS 输出无法启动。桌面字幕不受影响。", "OBS output could not start. Desktop subtitles are not affected."),
            ["Os_Fail"] = ("启动失败", "Failed to start"),
            ["Os_LanFwLong"] = ("局域网不可用：防火墙未开放，或有阻止规则。", "Local network unavailable: the firewall is closed or has a blocking rule."),
            ["Os_LanFw"] = ("局域网不可用", "LAN unavailable"),
            ["Os_LanPublicLong"] = ("局域网不可用：当前是公用网络。", "Local network unavailable: this is a public network."),
            ["Os_LanPublic"] = ("局域网不可用", "LAN unavailable"),
            ["Os_LanAdapterLong"] = ("局域网不可用：所选网卡已断开。", "Local network unavailable: the selected adapter is disconnected."),
            ["Os_LanAdapter"] = ("局域网不可用", "LAN unavailable"),
            ["Os_PortLong"] = ("端口 {0} 被其他程序占用。桌面字幕不受影响。", "Port {0} is used by another program. Desktop subtitles are not affected."),
            ["Os_Port"] = ("端口被占用", "Port in use"),
            ["Os_NewUrlLong"] = ("这台电脑的地址变了，请在 OBS 中更换网址。", "This computer's address changed. Update the URL in OBS."),
            ["Os_NewUrl"] = ("网址已变", "New URL"),
            ["Os_LostLong"] = ("已断开，等待恢复。OBS 会自动重新连接。", "Disconnected. OBS will reconnect automatically."),
            ["Os_Lost"] = ("等待恢复", "Reconnecting"),
            ["Os_OtherLong"] = ("已连接，但不是 OBS（{0} 个浏览器页面）", "Connected, but not OBS ({0} browser page(s))"),
            ["Os_Other"] = ("不是 OBS", "Not OBS"),
            ["Os_OnLong"] = ("OBS 已连接（{0} 个）", "OBS connected ({0})"),
            ["Os_On"] = ("已连接 {0} 个", "Connected: {0}"),
            ["Os_WaitLong"] = ("等待 OBS 连接。先检查 OBS 中的网址，再在 OBS 中点“刷新当前页面缓存”。", "Waiting for OBS. Check the URL in OBS, then click “Refresh cache of current page” there."),
            ["Os_Wait"] = ("等待 OBS", "Waiting for OBS"),
            ["Ob_Reset"] = ("恢复默认", "Reset"),
            ["Ob_PxHint"] = ("像素按 1920×1080 计算；1280×720 自动按比例缩小", "Pixels are for 1920×1080; 1280×720 scales down automatically"),
            ["Ob_Bottom"] = ("距底部", "Distance from bottom"),
            ["Ob_CenterX"] = ("水平位置", "Horizontal position"),
            ["Ob_LayoutHint"] = ("只影响 OBS", "OBS only"),
            ["Ob_Layout"] = ("OBS 字幕的大小和位置", "Size and position in OBS"),
            ["Ob_TestBusy"] = ("现在有真实字幕，测试字幕没有显示。", "Live subtitles are showing, so the test was skipped."),
            ["Ob_TestNone"] = ("OBS 未连接，测试字幕没有送出。", "OBS is not connected. The test subtitle was not sent."),
            ["Ob_TestOther"] = ("已送到 {0} 个页面，但没有识别到 OBS，请在 OBS 中查看是否出现。", "Sent to {0} page(s), but OBS was not recognized. Check whether it appears in OBS."),
            ["Ob_TestObs"] = ("已送到 OBS（{0} 个）。", "Sent to OBS ({0})."),
            ["Ob_TestLive"] = ("观众也会看到，请在开播前使用。", "Viewers will see it too. Use it before going live."),
            ["Ob_Check"] = ("检测连接", "Check connection"),
            ["Ob_Test"] = ("发送测试字幕", "Send test subtitle"),
            ["Ob_Plain"] = ("网址没有加密，知道网址的人都能看到字幕。请只在可信的网络中使用。", "The URL is not encrypted, and anyone who has it can read the subtitles. Use it only on a network you trust."),
            ["Ob_FwDelete"] = ("删除防火墙规则…", "Delete firewall rule…"),
            ["Ob_FwOk"] = ("已开放 TCP {0}，仅限专用网络中的本地子网", "TCP {0} open, private network and local subnet only"),
            ["Ob_Fw"] = ("防火墙", "Firewall"),
            ["Ob_CodeHint"] = ("更换后，旧网址立即失效", "The old URL stops working at once"),
            ["Ob_CodeChange"] = ("更换访问码…", "Change access code…"),
            ["Ob_Code"] = ("访问码", "Access code"),
            ["Ob_AdapterNone"] = ("没有可用的专用网络", "No private network available"),
            ["Ob_SelectAdapter"] = ("请先选择专用网络的网卡", "Select an adapter on a private network first."),
            ["Ob_AdapterPublic"] = ("{0} · 公用网络，不能使用", "{0} · public network, can't be used"),
            ["Ob_Adapter"] = ("网卡", "Network adapter"),
            ["Ob_PortHint"] = ("保存后不变，重启后不用重新设置 OBS", "Stays the same after a restart, so OBS needs no change"),
            ["Ob_PortChange"] = ("更换端口…", "Change port…"),
            ["Ob_Port"] = ("端口", "Port"),
            ["Ob_Hide"] = ("隐藏", "Hide"),
            ["Ob_Show"] = ("显示", "Show"),
            ["Ob_CopyBusy"] = ("剪贴板正被占用，请再点一次", "The clipboard is busy. Click again."),
            ["Ob_Copied"] = ("已复制", "Copied"),
            ["Ob_Copy"] = ("复制", "Copy"),
            ["Ob_UrlOff"] = ("打开 OBS 输出后显示网址", "Turn on OBS output to see the URL"),
            ["Ob_Url"] = ("字幕网址", "Subtitle URL"),
            ["Ob_DeskOff"] = ("关闭桌面字幕", "Turn off desktop subtitles"),
            ["Ob_Both"] = ("如果 OBS 采集了显示桌面字幕的画面，会出现两份字幕。", "If OBS captures the screen with desktop subtitles, they will appear twice."),
            ["Ob_LanHint"] = ("OBS 在另一台电脑上，需要开放一个端口", "OBS runs on another computer. Opens one port."),
            ["Ob_Lan"] = ("局域网", "Local network"),
            ["Ob_LocalHint"] = ("OBS 就在这台电脑上，不需要修改防火墙", "OBS runs here. No firewall change needed."),
            ["Ob_Local"] = ("本机（首选）", "This computer"),
            ["Ob_Hint"] = ("关闭或出错都不影响桌面字幕", "Turning it off never affects desktop subtitles"),
            ["St_NotSaved"] = ("文字只用于核对，不会保存。", "This text is for checking only and is never saved."),
            ["St_UseBrowserRoom"] = ("改用浏览器中的房间号", "Use the browser's room code"),
            ["St_RoomDiff"] = ("浏览器打开的是房间 {0}", "The browser has room {0} open"),
            ["St_RoomBad"] = ("房间号应为 3 到 16 个字母或数字", "The room code must be 3 to 16 letters or numbers"),
            ["St_RoomAuto"] = ("来自浏览器地址，也可以手动填写", "Taken from the browser address; you can also type it in"),
            ["St_RoomManual"] = ("手动填写，不会被浏览器中的房间号改掉", "Entered by you; the browser will not change it"),
            ["St_NotUsed"] = ("未使用", "Not used"),
            ["St_NoWords"] = ("还没有收到文字", "no text yet"),
            ["St_WordsAt"] = ("最近收到文字：{0} 秒前", "last text {0} s ago"),
            ["St_JoinTime"] = ("最近一次加入用时 {0:0.0} 秒", "Last join took {0:0.0} s"),
            ["St_Retry"] = ("重试", "Retry"),
            ["Sf_Slow"] = ("Sunflower 页面加载过慢，已等待 {0} 秒。", "The Sunflower page is loading slowly ({0} s so far)."),
            ["Sf_Failed"] = ("连不上 Sunflower。请检查房间号和网络。", "Can't connect to Sunflower. Check the room code and the network."),
            ["Sf_Assumed"] = ("已收到文字，按已加入处理（推定）。", "Text is arriving, so the room is assumed to be joined."),
            ["Sf_Unconfirmed"] = ("页面已打开，但无法确认已加入。请核对房间号。", "The page opened, but joining the room could not be confirmed. Check the room code."),
            ["Sf_Fallback"] = ("正在读取浏览器页面（{0}）。浏览器不能最小化。", "Reading the browser page ({0}). Keep the browser window open."),
            ["Sf_SilentFallback"] = ("实时字幕服务已连接，但没有送来文字。已自动改读浏览器页面（{0}）。浏览器不能最小化。", "Live captions are connected but bring no text, so the browser page ({0}) is read instead. Keep the browser window open."),
            ["Sf_Silent"] = ("已连接，但没有收到浏览器中出现过的文字。正在定时重新打开。请点“重试”，或在浏览器中保持会场页面打开。", "Connected, but the text seen in the browser did not arrive. The page is reopened from time to time. Click Retry, or keep the session page open in the browser."),
            ["Sf_AllLost"] = ("与 Sunflower 的连接已断开，正在重连（第 {0} 次）。", "Disconnected from Sunflower, reconnecting (attempt {0})."),
            ["Sf_EnLost"] = ("英文已断开，正在重连（第 {0} 次）。翻译继续显示。", "English disconnected, reconnecting (attempt {0}). The translation continues."),
            ["Sf_TrLost"] = ("翻译已断开，正在重连（第 {0} 次）。英文字幕继续显示。", "Translation disconnected, reconnecting (attempt {0}). English subtitles continue."),
            ["Sf_NoRoomHint"] = ("房间号是 Sunflower 会场网址中 /speaker/ 后面的字母和数字。也可以在 Chrome 或 Edge 中打开会场页面，软件会自动读取。", "The room code is the letters and numbers after /speaker/ in the Sunflower session address. You can also open the session page in Chrome or Edge and it is read automatically."),
            ["Sf_NoRoom"] = ("请填写房间号", "Enter the room code"),
            ["Ss_NoRuntime"] = ("缺少组件", "Missing part"),
            ["Ss_Slow"] = ("加载过慢", "Loading slowly"),
            ["Ss_Failed"] = ("连不上", "Can't connect"),
            ["Ss_Assumed"] = ("推定已加入", "Assumed joined"),
            ["Ss_Unconfirmed"] = ("未确认加入", "Not confirmed"),
            ["Ss_Silent"] = ("没有收到文字", "No text received"),
            ["Ss_Fallback"] = ("备用读取", "Backup source"),
            ["Ss_AllLost"] = ("正在重连", "Reconnecting"),
            ["Ss_EnLost"] = ("英文已断开", "No English"),
            ["Ss_TrLost"] = ("翻译已断开", "No translation"),
            ["Ss_Live"] = ("已连接", "Connected"),
            ["Ss_Joining"] = ("正在连接", "Connecting"),
            ["Ss_NoRoom"] = ("未填房间号", "No room code"),
            ["Foot_Tray"] = ("关闭窗口后继续在托盘运行", "Keeps running in the tray after you close this window"),
            ["Foot_AutoStart"] = ("开机后自动在右下角托盘运行", "Start automatically in the notification area"),
            ["Tab_ScreenN"] = ("屏幕 {0}", "Screen {0}"),
            ["Tab_Off"] = ("已关闭", "Off"),
            ["Tab_Style"] = ("内容与样式", "Content & style"),
            ["Tab_Desk"] = ("桌面字幕", "Desktop"),
            ["Tab_Obs"] = ("OBS 输出", "OBS output"),
            ["Tab_Source"] = ("Sunflower", "Sunflower"),
            // window / header
            ["Win_Title"] = ("字幕显示器 Subtitle Display", "Subtitle Display"),
            ["Hdr_Title"] = ("字幕显示器", "Subtitle Display"),
            ["Hdr_Sub"] = ("把 Sunflower 双语字幕叠加到 OBS 画面", "Bilingual Sunflower captions for OBS"),
            ["Ui_Language"] = ("界面语言", "Language"),

            // status
            ["St_Group"] = ("Sunflower 连接", "Sunflower connection"),
            ["St_Page"] = ("浏览器 / 页面", "Browser / page"),
            ["St_Lang"] = ("翻译语言", "Translation language"),
            ["St_En"] = ("英文 (最新)", "English (latest)"),
            ["St_Tr"] = ("翻译 (最新)", "Translation (latest)"),
            ["St_LangHint"] = ("（在 Sunflower 页面的下拉框中切换）", "(change it with the drop-down on the Sunflower page)"),
            ["St_LangUnknown"] = ("（未读取到）", "(not detected)"),
            ["Msg_Searching"] = ("正在查找 Sunflower 页面…", "Looking for the Sunflower page…"),
            ["Msg_Connected"] = ("已连接", "Connected"),
            ["Msg_NoTranslation"] = ("已连接（未找到 Translation 区域，可能被折叠）", "Connected (Translation panel not found – it may be collapsed)"),
            ["Msg_NoTranscript"] = ("已找到页面，但未找到 Transcript 区域（请保持 Sunflower 标签页为当前标签）", "Page found, but no Transcript panel (keep the Sunflower tab as the active tab)"),
            ["Msg_UiaFailed"] = ("UI Automation 初始化失败", "UI Automation failed to start"),
            ["Msg_Retry"] = ("读取出错，正在重试…", "Read error, retrying…"),
            ["Msg_FeedLive"] = ("已连接 Sunflower 实时字幕", "Connected to Sunflower live captions"),
            ["Msg_FeedJoining"] = ("正在连接 Sunflower 实时字幕…", "Connecting to Sunflower live captions…"),
            ["Msg_BrowserLive"] = ("已连接（读取浏览器页面）", "Connected (reading the browser page)"),
            ["Msg_NoSource"] = ("未找到 Sunflower：请在浏览器打开会场页面，或填写房间号", "Sunflower not found: open the session page in a browser, or enter the room code"),

            ["St_Source"] = ("数据来源", "Source"),
            ["Src_Feed"] = ("Sunflower 实时字幕服务（房间 {0}）", "Sunflower live caption service (room {0})"),
            ["Src_Browser"] = ("读取浏览器页面（{0}）", "Browser page ({0})"),
            ["Src_None"] = ("—", "—"),
            ["Src_NoRuntime"] = ("本机缺少 WebView2 运行库，只能读取浏览器页面（浏览器不能最小化）", "WebView2 runtime missing – browser reading only (keep the browser window open)"),
            ["St_Room"] = ("房间号", "Room code"),
            ["St_RoomHint"] = ("自动从浏览器地址获取，也可手动填写", "Detected from the browser address, or type it in"),
            ["St_Feed"] = ("实时字幕服务", "Live captions"),
            ["St_FeedCheck"] = ("直接读取 Sunflower 实时字幕（推荐：浏览器最小化、切换标签都能显示）", "Read Sunflower's live captions directly (recommended: works with the browser minimized or on another tab)"),
            ["Lang_FollowPage"] = ("读取浏览器时：跟随 Sunflower 页面选择的语言（{0}）", "When reading the browser: follows the language chosen on the Sunflower page ({0})"),
            ["Lang_FromRoom"] = ("列表来自该房间的语言设置", "List comes from the room's language settings"),

            ["D_AutoStart"] = ("开机启动", "Start with Windows"),
            ["D_AutoStartCheck"] = ("开机后自动在右下角托盘运行", "Start automatically in the notification area"),
            ["D_TrayHint"] = ("关闭或最小化本窗口后，程序在右下角托盘继续运行，字幕照常显示；右键托盘图标选择“退出”才会关闭。",
                              "Closing or minimizing this window keeps the program running in the notification area (bottom right) and the subtitles keep showing; right-click the tray icon and choose Exit to quit."),

            ["Tray_Open"] = ("打开设置", "Open settings"),
            ["Tray_Show"] = ("显示桌面字幕", "Show desktop subtitles"),
            ["Tray_AutoStart"] = ("开机自动启动", "Start with Windows"),
            ["Tray_Exit"] = ("退出", "Exit"),
            ["Tray_TipTitle"] = ("字幕显示器仍在运行", "Subtitle Display is still running"),
            ["Tray_TipText"] = ("字幕会继续输出。单击右下角图标打开设置，右键选择“退出”关闭程序。", "Subtitles keep running. Click the icon at the bottom right to open settings; right-click it and choose Exit to quit."),

            // display
            ["D_Group"] = ("显示设置", "Display"),
            ["D_Subtitles"] = ("字幕", "Subtitles"),
            ["D_Show"] = ("显示字幕", "Show subtitles"),
            ["D_Mode"] = ("显示语言", "Languages"),
            ["D_ModeEn"] = ("只显示英文（Transcript）", "English only (Transcript)"),
            ["D_ModeTr"] = ("只显示翻译（Translation）", "Translation only (Translation)"),
            ["D_ModeBoth"] = ("双语：英文 + 翻译", "Bilingual: English + translation"),
            ["D_Order"] = ("双语顺序", "Bilingual order"),
            ["D_OrderEnTop"] = ("英文在上，翻译在下", "English on top, translation below"),
            ["D_OrderTrTop"] = ("翻译在上，英文在下", "Translation on top, English below"),
            ["D_Screen"] = ("显示屏幕", "Screen"),
            ["D_Identify"] = ("识别屏幕", "Identify"),
            ["D_Refresh"] = ("刷新", "Refresh"),
            ["D_Position"] = ("字幕位置", "Position"),
            ["D_Edit"] = ("调整位置（拖动字幕框）", "Adjust position (drag the box)"),
            ["D_EditDone"] = ("完成调整", "Done"),
            ["D_ResetPos"] = ("恢复默认位置", "Reset position"),
            ["D_Lines"] = ("最多行数", "Max lines"),
            ["D_LinesHint"] = ("每种语言最多显示的行数", "lines per language"),
            ["D_Hold"] = ("停留时间", "Hold time"),
            ["D_HoldValue"] = ("{0:0.0} 秒", "{0:0.0} s"),
            ["D_Width"] = ("字幕宽度", "Width"),
            ["D_WidthValue"] = ("{0:0}% 屏宽", "{0:0}% of screen"),
            ["D_ScreenPrimary"] = ("屏幕 {0}（主屏幕）", "Screen {0} (primary)"),
            ["D_ScreenSecondary"] = ("屏幕 {0}（副屏幕）", "Screen {0} (secondary)"),

            // style
            ["S_Group"] = ("字幕样式（参考 YouTube 字幕选项）", "Caption style (YouTube-style options)"),
            ["S_Font"] = ("字体", "Font"),
            ["S_Size"] = ("字号", "Font size"),
            ["S_SizeValue"] = ("{0:0.0}% 屏高 ≈ {1} 像素", "{0:0.0}% of height ≈ {1} px"),
            ["S_TrScale"] = ("翻译字号比例", "Translation size"),
            ["S_Bold"] = ("粗体", "Bold"),
            ["S_BoldCheck"] = ("使用粗体", "Use bold text"),
            ["S_EnColor"] = ("英文文字颜色", "English text color"),
            ["S_TrColor"] = ("翻译文字颜色", "Translation text color"),
            ["S_TextOpacity"] = ("文字不透明度", "Text opacity"),
            ["S_Bg"] = ("背景颜色", "Background color"),
            ["S_BgOpacity"] = ("背景不透明度", "Background opacity"),
            ["S_Edge"] = ("字符边缘样式", "Character edge style"),
            ["S_EdgeNone"] = ("无", "None"),
            ["S_EdgeShadow"] = ("投影", "Drop shadow"),
            ["S_EdgeRaised"] = ("凸起", "Raised"),
            ["S_EdgeDepressed"] = ("凹陷", "Depressed"),
            ["S_EdgeOutline"] = ("描边", "Outline"),
            ["S_EdgeColor"] = ("边缘颜色", "Edge color"),
            ["S_YouTube"] = ("恢复 YouTube 默认样式", "Reset to YouTube defaults"),
            ["S_Yellow"] = ("预设：黄色大字（投影用）", "Preset: large yellow (projector)"),
            ["S_Preview"] = ("在桌面预览 5 秒", "Preview on desktop (5 s)"),

            ["C_White"] = ("白色", "White"),
            ["C_Yellow"] = ("黄色", "Yellow"),
            ["C_Green"] = ("绿色", "Green"),
            ["C_Cyan"] = ("青色", "Cyan"),
            ["C_Blue"] = ("蓝色", "Blue"),
            ["C_Magenta"] = ("品红", "Magenta"),
            ["C_Red"] = ("红色", "Red"),
            ["C_Black"] = ("黑色", "Black"),

            // tips
            ["Tip_Title"] = ("使用提示", "Tips"),
            ["Tip_1"] = ("1. 在 Chrome 或 Edge 中打开 app.sunflowerai.io 的会场页面，程序会自动识别。",
                         "1. Open your app.sunflowerai.io session page in Chrome or Edge – it is detected automatically."),
            ["Tip_2"] = ("2. 程序从浏览器地址自动获取房间号，然后直接读取 Sunflower 实时字幕；之后浏览器最小化、切换到其他标签、被 PPT 全屏挡住都不影响字幕。",
                         "2. The room code is taken from the browser address automatically; the program then reads Sunflower's live captions directly, so minimizing the browser, switching tabs or a full-screen PowerPoint does not stop the subtitles."),
            ["Tip_3"] = ("3. 翻译语言在上方“翻译语言”中选择，列表来自该房间的语言设置。",
                         "3. Choose the translation language above; the list comes from the room's language settings."),
            ["Tip_4"] = ("4. 关闭或最小化本窗口，程序会在右下角托盘继续运行；右键托盘图标选择“退出”才会关闭。本程序只读取浏览器内容，不会修改网页或浏览器。",
                         "4. Closing or minimizing this window keeps the program running in the tray; right-click the tray icon and choose Exit to quit. The program only reads the browser and never changes the page or the browser."),

            // overlay / misc
            ["O_Hint"] = ("拖动此框调整字幕位置（可拖到其他屏幕）", "Drag this box to move the subtitles (also onto another screen)"),
            ["App_Running"] = ("字幕显示器已经在运行。", "Subtitle Display is already running."),
        };

        public static string Get(string key)
        {
            if (!T.TryGetValue(key, out var v)) return key;
            return Current == "en" ? v.En : v.Zh;
        }

        public static string Format(string key, params object[] args) =>
            string.Format(CultureInfo.CurrentCulture, Get(key), args);

        /// <summary>"zh" or "en" from a saved setting; empty = installer choice, else Windows language.</summary>
        public static string Resolve(string? setting)
        {
            if (setting == "zh" || setting == "en") return setting;
            try
            {
                // written by the installer: [UI] Language=chs|en
                var ini = Path.Combine(AppContext.BaseDirectory, "defaults.ini");
                if (File.Exists(ini))
                    foreach (var line in File.ReadAllLines(ini))
                    {
                        var l = line.Trim();
                        if (l.StartsWith("Language=", StringComparison.OrdinalIgnoreCase))
                            return l.Substring(9).Trim().Equals("en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";
                    }
            }
            catch { }
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "zh" : "en";
        }

        static ResourceDictionary? _dict;

        public static void Apply(string lang)
        {
            Current = lang == "en" ? "en" : "zh";
            var d = new ResourceDictionary();
            foreach (var key in T.Keys) d[key] = Get(key);
            var merged = Application.Current.Resources.MergedDictionaries;
            if (_dict != null) merged.Remove(_dict);
            merged.Add(d);
            _dict = d;
        }
    }
}
