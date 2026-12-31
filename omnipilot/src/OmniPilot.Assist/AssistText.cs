namespace OmniPilot.Assist;

/// <summary>本模块的界面文字。两种语言的键必须相同。</summary>
internal static class AssistText
{
    private static readonly (string Key, string Zh, string En)[] All =
    [
        ("send", "发送", "Send"), ("copy", "复制", "Copy"), ("stop", "停止", "Stop"), ("cancel", "取消", "Cancel"), ("view", "查看", "View"),
        ("copied", "已复制。", "Copied."), ("copy_failed", "不能复制：剪贴板正被其他软件占用，请再试一次。", "Couldn't copy: another app is using the clipboard. Try again."),
        ("failed", "没有完成，请再试一次。", "It didn't finish. Try again."), ("open", "打开 {0}", "Open {0}"),
        ("fast", "快速模型", "Fast model"), ("strong", "强模型", "Strong model"), ("meta", "{0}，{1}，{2}", "{0}, {1}, {2}"),
        ("from.selection", "选中的文字", "Selected text"), ("from.region", "截图区域", "Screen area"), ("from.speech", "说话", "Speech"), ("from.file", "选择文件", "Choose file"),
        ("hotkey.title", "快捷键不能使用", "Shortcut unavailable"), ("hotkey.text", "“{0}”的快捷键 {1} 已被其他软件占用，或写法不对。请在“设置”中换一个。", "The shortcut {1} for “{0}” is used by another app or isn't valid. Change it in Settings."),
        ("shot", "截图提问", "Ask about a screenshot"), ("shot.hint", "想问这张截图什么？", "What do you want to ask about this?"),

        // 语音
        ("voice", "连续对话", "Conversation"), ("voice.hold", "按住说话", "Hold to talk"), ("voice.hold_button", "按住这里说话", "Hold here to talk"), ("voice.holding", "正在听，松开结束", "Listening. Release to finish"),
        ("voice.mode", "语音方式", "Voice mode"), ("voice.level", "麦克风音量", "Microphone level"), ("voice.start", "开始对话", "Start"), ("voice.end", "结束对话", "End"),
        ("voice.mute", "静音", "Mute"), ("voice.unmute", "取消静音", "Unmute"), ("voice.session", "语音对话", "Voice conversation"), ("voice.length", "通话 {0} 秒", "{0} seconds"),
        ("voice.idle", "30 秒没有人说话会自动结束，结束后不上传声音。", "Ends after 30 seconds of silence. Nothing is uploaded after that."),
        ("voice.empty", "直接说要做的事，例如“打开记事本”。可以随时打断或改变要求。", "Just say what you want, such as “open Notepad”. You can interrupt or change your mind at any time."),
        ("voice.connecting", "正在连接…", "Connecting…"), ("voice.uploading", "正在听，声音正在上传", "Listening. Audio is being uploaded"), ("voice.not_uploading", "已连接，声音没有上传", "Connected. Audio isn't being uploaded"),
        ("voice.muted", "已静音，声音没有上传", "Muted. Audio isn't being uploaded"), ("voice.standby", "待命：正在听，没有上传声音", "Standby: listening, nothing uploaded"), ("voice.off", "麦克风关闭，没有上传声音", "Microphone off. Nothing is uploaded"),
        ("voice.from_codex", "来源：Codex 订阅语音", "Source: Codex subscription"), ("voice.from_api", "来源：OpenAI API 语音", "Source: OpenAI API"),
        ("voice.who.you", "你", "You"), ("voice.who.me", "OmniPilot", "OmniPilot"), ("voice.who.cut", "OmniPilot（被你打断）", "OmniPilot (interrupted)"), ("voice.who.talking", "你正在说", "You're speaking"), ("voice.who.note", "提示", "Note"),
        ("voice.wait", "说完后按新的要求继续", "Will continue with your change when you finish"), ("voice.more", "已作为补充要求。", "Added to the current task."), ("voice.direct", "直接执行，{0} 秒", "Done directly, {0} s"),
        ("voice.done", "好了。", "Done."), ("voice.not_done", "没有做成。", "That didn't work."), ("voice.stopped", "已停止。", "Stopped."), ("voice.answered", "已用于回答确认", "Used to answer the confirmation"),
        ("voice.ask_again", "要执行吗？请说“可以”或“取消”。", "Should I do it? Please say “yes” or “cancel”."),
        ("voice.not_counted", "刚才正在朗读，听到的话不算确认。请再说一次。", "I was speaking, so what I heard doesn't count as an answer. Please say it again."),
        ("voice.unfinished", "没有完成：{0}", "Not finished: {0}"), ("voice.rest", "全文在主界面。", "The full text is in the main window."),
        ("voice.no_sound", "不能读出回答", "Answers can't be read aloud"), ("voice.no_device", "没有找到可用的扬声器或耳机，回答只显示文字。", "No speaker or headphones were found, so answers are shown as text only."),
        ("voice.no_chinese", "Windows 没有安装中文朗读语音，中文回答只显示文字。可以在 Windows 设置的“时间和语言 > 语音”中添加。", "Windows has no Chinese voice installed, so Chinese answers are shown as text only. You can add one in Windows Settings under Time & language > Speech."),
        ("voice.no_english", "Windows 没有安装英文朗读语音，英文回答只显示文字。可以在 Windows 设置的“时间和语言 > 语音”中添加。", "Windows has no English voice installed, so English answers are shown as text only. You can add one in Windows Settings under Time & language > Speech."),
        ("voice.waiting", "等你叫名字：由这台电脑听，没有上传声音", "Waiting for its name on this PC, nothing uploaded"), ("voice.called", "我在，请说", "I'm listening"), ("voice.called_text", "30 秒没有说话就重新待命。", "Goes back to waiting after 30 seconds of silence."),
        ("voice.lost", "对话已断开。", "The conversation was disconnected."), ("voice.error", "语音服务出错：{0}", "Voice service error: {0}"),
        ("voice.blocked", "现在不能使用语音", "Voice isn't available right now"), ("voice.blocked_mic", "语音已停用", "Voice is off"),
        ("voice.text_works", "文字任务不受影响。", "Text tasks still work."), ("voice.choose", "选择", "Choose"),
        ("voice.choose_text", "只用文字", "Text only"), ("voice.choose_text_note", "继续使用订阅额度，不产生费用。", "Keeps using your subscription. No charges."),
        ("voice.choose_api", "改用 API 语音", "Use API voice"), ("voice.use_api", "改用 API", "Use API"),
        ("voice.choose_api_note", "会产生费用：每分钟约 $0.05，一次最少按 15 秒计。到上限就停止：每次 {0}，每天 {1}。", "Costs about $0.05 per minute, 15 seconds minimum. Stops at your limits: {0} per conversation, {1} per day."),
        ("voice.choose_api_key", "会产生费用：每分钟约 $0.05，到上限就停止（每次 {0}，每天 {1}）。要先在“设置”中填写 OpenAI 密钥。", "Costs about $0.05 per minute and stops at your limits ({0} per conversation, {1} per day). Add an OpenAI key in Settings first."),
        ("voice.no_limit", "不设上限", "no limit"), ("voice.no_api_before", "你选择之前不会使用 API。以后可以在“设置”里更改。", "The API isn't used until you choose it. You can change this later in Settings."),
        ("voice.retry", "再试一次", "Try again"), ("voice.download", "下载 WebView2（微软官方网站）", "Download WebView2 (Microsoft website)"),
        ("voice.text_only", "你选择了只用文字，语音没有打开。", "You chose text only, so voice is off."),
        ("voice.over.task", "每次", "per-conversation"), ("voice.over.day", "每天", "daily"), ("voice.over.month", "每月", "monthly"),
        ("voice.fail.budget", "API 语音会超过你设置的{0}费用上限，已停止。", "API voice would exceed your {0} spending limit, so it stopped."),
        ("voice.fail.old", "这台电脑上的 Codex 没有实时语音功能，可能需要更新。", "Codex on this PC doesn't support live voice. It may need an update."), ("voice.fail.refused", "Codex 没有接受语音连接：{0}", "Codex refused the voice connection: {0}"),
        ("voice.fail.codex", "没有连接到 Codex。", "Couldn't connect to Codex."), ("voice.fail.timeout", "连接语音服务超时。", "The voice service took too long to respond."), ("voice.fail.webrtc", "语音连接没有建立，可能是网络限制。", "The voice connection couldn't be made. The network may be blocking it."),
        ("voice.fail.no_key", "还没有填写 OpenAI 密钥。", "No OpenAI key has been added."), ("voice.fail.key", "OpenAI 密钥无效。", "The OpenAI key isn't valid."), ("voice.fail.busy", "OpenAI 现在请求太多或余额不足。", "OpenAI is rate-limiting requests or your credit has run out."),
        ("voice.fail.api", "OpenAI 没有接受语音连接（{0}）。", "OpenAI refused the voice connection ({0})."), ("voice.fail.offline", "不能连接网络。", "Can't reach the network."),
        ("voice.fail.mic", "没有找到麦克风。接好后点“再试一次”。", "No microphone was found. Connect one and try again."), ("voice.fail.mic_denied", "Windows 不允许使用麦克风。请在 Windows 设置的“隐私 > 麦克风”中允许桌面应用。", "Windows is blocking the microphone. Allow desktop apps under Privacy > Microphone in Windows Settings."),
        ("voice.fail.mic_busy", "麦克风不能打开，可能正被其他软件独占。", "The microphone can't be opened. Another app may be using it exclusively."), ("voice.fail.webview", "没有安装 Microsoft Edge WebView2，语音需要它。", "Microsoft Edge WebView2 isn't installed. Voice needs it."),
        ("voice.fail.page", "语音组件意外停止。", "The voice component stopped unexpectedly."),
        ("voice.local.title", "语音改由这台电脑识别", "Voice now runs on this PC"),
        ("voice.local.ready", "基本操作可用（本机识别）", "Basic actions available (recognized on this PC)"),
        ("voice.local.basic", "现在只能做基本操作：打开软件和文件夹、窗口、音量、滚动、复制粘贴、搜索、关机和重启。例如“打开记事本”。声音不会离开这台电脑。", "Only basic actions work right now: opening apps and folders, windows, volume, scrolling, copy and paste, search, shut down and restart. For example, “open Notepad”. Audio stays on this PC."),
        ("voice.local.with_model", "说的话由 Windows 识别，声音不会离开这台电脑，识别成文字后照常处理。准确度不如语音服务。", "Windows recognizes your speech on this PC, and the text is handled as usual. Audio stays here. It's less accurate than a voice service."),
        ("voice.local.why", "没有使用语音服务的原因：{0}", "Why the voice service isn't used: {0}"),
        ("voice.local.none", "{0}\n这台电脑也没有安装 Windows 语音识别，所以语音不能使用。可以在 Windows 设置的“时间和语言 > 语言”中，打开中文的“选项”，下载“语音”，再点“再试一次”。", "{0}\nWindows speech recognition isn't installed on this PC either, so voice can't be used. In Windows Settings, open Time & language > Language, choose Options for your language, download Speech, then select “Try again”."),
        ("voice.local.live", "正在听，声音没有离开这台电脑", "Listening. Audio stays on this PC"), ("voice.from_local", "来源：这台电脑", "Source: this PC"),
        ("voice.local.again", "没有听清，请再说一次。", "I didn't catch that. Please say it again."), ("voice.local.checking", "正在重新检查 Codex…", "Checking Codex again…"),
        ("voice.local.other", "其他方式", "Other options"), ("voice.local.choose", "选择语音方式", "Choose how voice works"), ("voice.local.keep", "继续用这台电脑识别", "Keep using this PC"),
        ("voice.local.idle", "30 秒没有人说话会自动结束。声音一直留在这台电脑。", "Ends after 30 seconds of silence. Audio stays on this PC."),
        ("voice.local.text_basic", "没有可用的模型时，文字也只能做基本操作。", "Without a model, typed commands are limited to basic actions too."), ("voice.local.text_note", "不使用语音，不产生费用。", "Voice stays off. No charges."),

        // 屏幕
        ("screen.pick", "拖动选出一个区域，按 Esc 取消", "Drag to select an area. Press Esc to cancel"), ("screen.copy", "读取选中的文字", "Read the selected text"),
        ("screen.forbidden", "这个窗口在禁止名单中，不能读取。", "This window is on your blocked list."), ("screen.locked", "屏幕已锁定或远程会话已断开。", "The screen is locked or the remote session is disconnected."),
        ("screen.no_window", "没有找到正在使用的窗口。", "No active window was found."), ("screen.password", "密码框中的内容不能读取。", "Password fields can't be read."),
        ("screen.no_selection", "没有选中文字。请先在其他软件中选中文字，再试一次。", "No text is selected. Select some text in another app and try again."), ("screen.window_gone", "原来的窗口已经关闭或不能切换到前面。", "The original window has closed or can't be brought forward."),
        ("screen.changed", "原来选中的文字已经变了，没有写回。可以复制译文自己粘贴。", "The original selection has changed, so nothing was written. You can copy the translation instead."),
        ("screen.denied", "没有得到确认，没有写回。", "Not confirmed, so nothing was written."), ("screen.view_only", "现在的权限是“只看”，不能写回。可以复制译文。", "Permission is view only, so nothing was written. You can copy the translation."),
        ("screen.user_only", "这个位置只能由你自己填写。", "Only you can fill in this field."), ("screen.stopped", "已停止，没有写完。", "Stopped before finishing."), ("screen.suspicious", "窗口中有可疑的指令，已停下，没有写回。", "Suspicious instructions were found in the window, so nothing was written."),
        ("screen.not_written", "没有写进去。可以复制译文自己粘贴。", "It couldn't be written. You can copy the translation instead."), ("screen.grab_failed", "截图失败，请再试一次。", "The screenshot failed. Try again."),

        // 检索
        ("search", "检索", "Search"), ("search.hint", "想查什么？", "What do you want to look up?"), ("search.ask", "检索", "Search"), ("search.browser", "用浏览器打开结果", "Open results in browser"),
        ("search.more", "继续问", "Ask a follow-up"), ("search.sources", "来源", "Sources"), ("search.open", "点来源会在浏览器中打开。", "Click a source to open it in your browser."),
        ("search.earlier", "这些是“{0}”的来源。", "These are the sources for “{0}”."),
        ("search.unreported", "这些网址由模型写出，搜索服务没有另外确认，请打开核对。", "These links were written by the model and weren't confirmed by the search service. Open them to check."),
        ("search.none", "没有来源：这是模型自己的回答，请核对。", "No sources: this is the model's own answer. Please check it."), ("search.busy", "正在搜索网页…", "Searching the web…"),

        // 翻译
        ("translate", "翻译", "Translate"), ("translate.zh", "中文", "Chinese"), ("translate.en", "英文", "English"), ("translate.swap", "交换方向", "Swap direction"), ("translate.original", "原文", "Original"), ("translate.result", "译文", "Translation"),
        ("translate.hint", "选中其他软件里的文字后按 {0}，或在这里输入", "Select text in another app and press {0}, or type here"), ("translate.hint_type", "在这里输入或粘贴要翻译的文字", "Type or paste the text to translate"), ("translate.copy", "复制译文", "Copy translation"), ("translate.write_back", "写回原来的位置", "Write back"),
        ("translate.again", "重新翻译", "Translate again"), ("translate.busy", "正在翻译…", "Translating…"), ("translate.from", "来自“{0}”", "From “{0}”"),
        ("translate.back_note", "写回会替换“{0}”中选中的文字，执行前按当前权限问你。", "Writing back replaces the selected text in “{0}”. You'll be asked first if your permission setting requires it."),
        ("translate.written", "已写回“{0}”。", "Written back to “{0}”."), ("translate.speak", "请说要翻译的话。", "Say what you want translated."), ("translate.no_speech", "没有听到要翻译的话。", "Nothing was heard."),
        ("translate.image", "截图中的文字", "Text in a screenshot"), ("translate.no_text", "截图中没有找到文字。", "No text was found in the screenshot."),

        // 解题
        ("solve", "解题和方案", "Problems and plans"), ("solve.new", "新问题", "New"), ("solve.recent", "最近", "Recent"), ("solve.from", "题目来自", "Get the problem from"),
        ("solve.hint", "输入题目或要写的方案；有截图或文件时可以只写补充说明", "Type a problem or the plan you need. With a screenshot or file, just add any notes"), ("solve.go", "开始解答", "Solve"),
        ("solve.background", "强模型在后台处理，你可以继续用电脑，完成后会通知。", "The strong model works in the background. Keep using your PC; you'll be notified."),
        ("solve.question", "题目", "Problem"), ("solve.answer", "答案", "Answer"), ("solve.follow", "追问", "Follow-up"), ("solve.more", "继续追问这道题", "Ask a follow-up about this"),
        ("solve.save_md", "保存为 Markdown", "Save as Markdown"), ("solve.save_word", "保存为 Word", "Save as Word"), ("solve.files", "题目文件", "Problem files"), ("solve.image", "截图中的题目", "Problem in a screenshot"),
        ("solve.running", "正在解答", "Working"), ("solve.done", "已完成", "Done"), ("solve.unfinished", "没有完成", "Not finished"), ("solve.busy", "强模型正在解答…", "The strong model is working…"),
        ("solve.notice", "解答完成：{0}", "Answer ready: {0}"), ("solve.notice_failed", "没有解答完：{0}", "Not finished: {0}"),
        ("solve.saved", "已保存：{0}", "Saved: {0}"), ("solve.no_access", "不能保存“{0}”：没有写入权限。答案还在这里，请换一个位置。", "Couldn't save “{0}”: no permission to write there. The answer is still here; choose another location."),
        ("solve.in_use", "不能保存“{0}”：文件正被其他软件使用。答案还在这里，请关闭那个文件或换一个名称。", "Couldn't save “{0}”: another app is using the file. The answer is still here; close that file or use another name."),
        ("solve.not_saved", "不能保存“{0}”：位置不存在或磁盘不能写入。答案还在这里，请换一个位置。", "Couldn't save “{0}”: the location doesn't exist or can't be written. The answer is still here; choose another location."),
        ("solve.too_big", "文件太大，请只选需要的部分。", "The file is too large. Use only the part you need."), ("solve.type", "不支持这种文件。可以用文本、Word 和图片；PDF 请用“截图区域”。", "This file type isn't supported. Use text, Word or image files; for PDF, use “Screen area”."),
        ("solve.unreadable", "不能读取“{0}”，文件可能已损坏或正在使用。", "Couldn't read “{0}”. It may be damaged or in use."), ("solve.empty", "文件中没有文字。", "The file has no text."),

        // 指导
        ("guide", "教我点哪里", "Show me where to click"), ("guide.hint", "想学做什么？例如：怎样在这里插入表格", "What to learn? For example: how to insert a table here"), ("guide.start", "开始", "Start"),
        ("guide.looking", "正在看当前窗口…", "Looking at the current window…"), ("guide.step", "第 {0} 步，共 {1} 步：", "Step {0} of {1}: "), ("guide.step_only", "第 {0} 步：", "Step {0}: "),
        ("guide.auto", "只指导，不会动你的鼠标和键盘。点完后自动显示下一步。", "Guidance only: your mouse and keyboard won't be touched. The next step appears after you click."), ("guide.only", "只指导，不会动你的鼠标和键盘。", "Guidance only: your mouse and keyboard won't be touched."),
        ("guide.next_button", "下一步", "Next"), ("guide.again", "重新标出", "Mark again"), ("guide.end", "结束指导", "End"), ("guide.next", "下一步", "Next step"), ("guide.remark", "重新标出", "Mark again"),
        ("guide.no_overlay", "标注功能没有启动。", "The on-screen marker isn't running."), ("guide.failed", "没有找到要标出的位置。可以换个说法再试。", "Couldn't find what to point at. Try asking another way."),

        // 任务
        ("todo", "任务清单", "To-do list"), ("todo.hint", "说说要做的事，例如：周五开会，周四晚上提醒我带资料", "What's coming up? For example: meeting Friday, remind me Thursday to bring the files"), ("todo.plan", "整理成任务", "Turn into tasks"),
        ("todo.planning", "正在整理…", "Working on it…"), ("todo.plan_failed", "没有整理出任务，请换个说法再试。", "No tasks were found. Try saying it another way."), ("todo.draft", "整理出 {0} 项，请检查后保存。", "{0} tasks found. Check them, then save."),
        ("todo.draft_list", "整理出 {0} 项，还没有保存：", "{0} tasks found, not saved yet:"), ("todo.draft_due", "（提醒：{0}）", " (reminder: {0})"),
        ("todo.fixed_day", "原话是“{0}”，日期已从 {1} 改为 {2}。", "You said “{0}”, so the date was changed from {1} to {2}."), ("todo.added_day", "原话是“{0}”，已补上提醒时间。", "You said “{0}”, so a reminder was added."),
        ("todo.check_day", "请检查日期：原话是“{0}”。", "Check the date: you said “{0}”."), ("todo.check_unknown", "请检查日期：原话中没有找到。", "Check the date: it isn't in what you said."),
        ("todo.discard", "放弃", "Discard"), ("todo.save", "保存", "Save"), ("todo.remove", "去掉", "Remove"), ("todo.discarded", "已放弃，没有保存。", "Discarded. Nothing was saved."), ("todo.saved", "已保存 {0} 项。", "{0} saved."),
        ("todo.bad_time", "时间“{0}”无法识别，请写成 2026-01-31 20:00，或留空。", "Couldn't read the time “{0}”. Write it like 2026-01-31 20:00, or leave it empty."),
        ("todo.empty", "还没有任务。", "No tasks yet."), ("todo.task", "任务", "Task"), ("todo.due", "提醒", "Reminder"), ("todo.due_format", "例如 2026-01-31 20:00；留空表示不提醒", "For example 2026-01-31 20:00. Leave empty for no reminder"), ("todo.who", "谁来做", "Who"), ("todo.state", "状态", "Status"),
        ("todo.no_reminder", "没有提醒", "No reminder"), ("todo.me", "我", "Me"), ("todo.strong", "后台强模型", "Strong model"),
        ("todo.open", "没有完成", "To do"), ("todo.done", "已完成", "Done"), ("todo.running", "处理中，{0}", "Working, {0}"), ("todo.failed", "没有做完", "Not finished"),
        ("todo.finish", "完成", "Done"), ("todo.reopen", "重新打开", "Reopen"), ("todo.again", "再试一次", "Try again"), ("todo.view", "查看", "View"), ("todo.delete", "删除", "Delete"), ("todo.delete_ask", "删除“{0}”？", "Delete “{0}”?"),
        ("todo.remind", "提醒：{0}", "Reminder: {0}"), ("todo.from", "，来自“{0}”", ", from “{0}”"), ("todo.missed", "{0}。软件关闭期间错过了这个提醒。", "{0}. You missed this while OmniPilot was closed."), ("todo.snooze", "10 分钟后再提醒", "Remind me in 10 minutes"),
        ("todo.running_note", "提醒需要 OmniPilot 在运行。软件关闭期间错过的提醒，下次启动时显示。", "Reminders need OmniPilot to be running. Any missed while it's closed appear the next time it starts."),
    ];

    public static readonly IReadOnlyDictionary<string, string> Zh = All.ToDictionary(t => "assist." + t.Key, t => t.Zh);
    public static readonly IReadOnlyDictionary<string, string> En = All.ToDictionary(t => "assist." + t.Key, t => t.En);
}
