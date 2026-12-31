namespace OmniPilot.UI;

/// <summary>界面的中英文文字。</summary>
internal static class UiText
{
    private static readonly (string Key, string Zh, string En)[] All =
    [
        ("ui.send", "发送", "Send"), ("ui.stop", "停止", "Stop"), ("ui.view", "查看", "View"), ("ui.ok", "知道了", "OK"), ("ui.cancel", "取消", "Cancel"),
        ("ui.continue", "继续", "Continue"),
        ("ui.hold", "按住说话", "Hold to talk"), ("ui.talk", "对话", "Chat"), ("ui.history", "历史", "History"),
        ("ui.main.title", "OmniPilot", "OmniPilot"), ("ui.main.navigation", "功能", "Features"),
        ("ui.main.hint", "说出要做的事，或者补充、改变正在做的任务", "Say what you need, or change the running task"),
        ("ui.main.empty", "还没有对话。可以试试“音量调到 30%”，或者“打开计算器”。", "Nothing here yet. Try “volume 30%” or “open Calculator”."),
        ("ui.main.stop_hint", "也可以连按两次 Esc，或者移动鼠标", "Esc twice or moving the mouse also stops"),
        ("ui.main.background", "强模型正在后台处理，已用 {0}", "The strong model is working in the background, {0}"),
        ("ui.main.background_hint", "你可以继续说话或操作，完成后会通知你。", "You can keep working. You will be notified when it is done."),
        ("ui.main.more", "补充要求：{0}", "Added: {0}"),

        ("ui.bar.title", "OmniPilot 输入条", "OmniPilot command bar"), ("ui.bar.hint", "要做什么？", "What do you need?"),
        ("ui.bar.direct", "直接执行，不用模型", "Runs directly, no model"),
        ("ui.bar.model", "交给模型：“{0}”", "Ask the model: “{0}”"),
        ("ui.bar.more", "补充正在做的任务：“{0}”", "Add to the running task: “{0}”"),
        ("ui.bar.model_sub", "快速模型，用 {0}", "Fast model via {0}"), ("ui.bar.no_source", "现在没有可用的模型，只能做基本操作", "No model is available now, basic actions only"),

        ("ui.permission", "权限", "Permission"), ("ui.permission.view_only", "只看不动", "View only"),
        ("ui.permission.ask_each", "每步确认", "Ask each step"), ("ui.permission.auto", "自动执行", "Automatic"),
        ("ui.source", "来源", "Source"), ("ui.source.codex", "Codex", "Codex"), ("ui.source.claude", "Claude Code", "Claude Code"), ("ui.source.api", "只用 API", "API only"),
        ("ui.quota", "额度", "Limits"), ("ui.quota.now", "现在使用：{0}", "In use: {0}"), ("ui.quota.waiting", "正在等待", "Waiting"),
        ("ui.quota.unusable", "{0} 现在不能用", "{0} cannot be used now"), ("ui.quota.account", "账号：{0}", "Account: {0}"), ("ui.quota.plan", "套餐：{0}", "Plan: {0}"),
        ("ui.quota.basics", "基本操作仍然可以使用，例如打开软件、调整音量。也可以在上面换一个来源。", "Basic actions such as opening apps and changing the volume still work. You can also choose another source above."),
        ("ui.quota.subscription", "{0} 订阅", "{0} subscription"), ("ui.quota.5h", "5 小时额度", "5-hour limit"), ("ui.quota.week", "每周额度", "Weekly limit"), ("ui.quota.other", "其他额度", "Other limit"),
        ("ui.quota.left", "剩 {0}%", "{0}% left"), ("ui.quota.reset", "{0} 重置", "Resets {0}"), ("ui.quota.unknown", "还没有读到额度。第一次使用后显示。", "No limits read yet. Shown after first use."),
        ("ui.quota.bar", "{0} 订阅：{1}", "{0}: {1}"), ("ui.quota.bar5h", "5 小时剩 {0}%", "5-hour {0}% left"), ("ui.quota.barweek", "每周剩 {0}%", "weekly {0}% left"),
        ("ui.quota.recheck", "重新检查", "Check again"),
        ("ui.cost.backup", "{0}（备用，估算费用）", "{0} (backup, estimated)"), ("ui.cost.main", "{0}（估算费用）", "{0} (estimated)"),
        ("ui.cost.task", "本次", "This task"), ("ui.cost.day", "今天", "Today"), ("ui.cost.month", "本月", "This month"),
        ("ui.cost.limit", "{0}，上限 {1}", "{0} of {1}"), ("ui.cost.none", "{0}，没有上限", "{0}, no limit"),
        ("ui.now", "现在", "Now"), ("ui.now.seeing", "正在看“{0}”窗口", "Viewing “{0}”"), ("ui.now.not_seeing", "没有看屏幕", "Not viewing the screen"),

        ("ui.time.today", "今天 {0}", "today {0}"), ("ui.time.seconds", "{0} 秒", "{0} s"), ("ui.time.minutes", "{0} 分 {1} 秒", "{0} min {1} s"),

        ("ui.state.running", "正在执行", "Running"), ("ui.state.waiting_confirm", "等你确认", "Waiting for you"), ("ui.state.paused", "已暂停", "Paused"),
        ("ui.state.completed", "已完成", "Done"), ("ui.state.unfinished", "未完成", "Not finished"), ("ui.state.stopped", "已停止", "Stopped"),
        ("ui.state.direct", "已完成。直接执行，没有用模型。", "Done. Ran directly without a model."),
        ("ui.state.thinking", "正在处理…", "Working…"),

        ("ui.tool.observe", "查看窗口", "Read the window"), ("ui.tool.window", "排列窗口", "Arrange windows"), ("ui.tool.point_at", "标出位置", "Point at a control"),
        ("ui.tool.ask_user", "提问", "Ask a question"), ("ui.tool.report_injection", "报告可疑文字", "Report suspicious text"), ("ui.tool.finish", "检查结果", "Check the result"),
        ("ui.tool.open_app", "打开软件", "Open an app"), ("ui.tool.open_file", "打开文件", "Open a file"), ("ui.tool.open_url", "打开网址", "Open an address"),
        ("ui.tool.find_file", "查找文件", "Find files"), ("ui.tool.volume", "调整音量", "Change the volume"), ("ui.tool.power", "关机或重启", "Shut down or restart"),
        ("ui.step.source", "改用 {1}（原来是 {0}）", "Switched to {1} (was {0})"),
        ("ui.step.uncertain", "不确定", "Uncertain"), ("ui.step.failed", "没有成功", "Failed"), ("ui.step.planned", "没有执行", "Not run"),

        ("ui.history.search", "搜索任务和步骤", "Search tasks and steps"), ("ui.history.all", "全部状态", "All states"),
        ("ui.history.days1", "今天", "Today"), ("ui.history.days7", "最近 7 天", "Last 7 days"), ("ui.history.days30", "最近 30 天", "Last 30 days"), ("ui.history.any", "全部时间", "Any time"),
        ("ui.history.delete", "删除", "Delete"), ("ui.history.delete_all", "删除全部历史", "Delete all history"),
        ("ui.history.ask_one", "删除这条记录？", "Delete this record?"), ("ui.history.ask_all", "删除全部历史？", "Delete all history?"),
        ("ui.history.ask_text", "删除后不能恢复。费用记录会保留，用来计算上限。", "This cannot be undone. Cost records are kept for the limits."),
        ("ui.history.summary", "{0}，{1} 步，{2}", "{0}, {1} steps, {2}"), ("ui.history.source", "{0}，API 费用 {1}。用时不含等你确认的时间。", "{0}, API cost {1}. Times exclude waiting for your approval."),
        ("ui.history.no_model", "没有用模型", "No model used"), ("ui.history.step", "步骤", "Step"), ("ui.history.confirm", "确认", "Approval"),
        ("ui.history.decide", "决定", "Decide"), ("ui.history.act", "执行", "Act"), ("ui.history.verify", "检查", "Check"), ("ui.history.result", "结果", "Result"),
        ("ui.history.empty", "没有符合的记录。", "No matching records."), ("ui.history.pictures", "截图没有保存。", "Screenshots are not saved."),
        ("ui.confirm.user", "你已确认", "You approved"), ("ui.confirm.none", "不需要", "Not needed"), ("ui.confirm.denied", "你没有同意", "You declined"),
        ("ui.confirm.timedout", "没有回答", "No answer"), ("ui.confirm.refused", "不允许", "Not allowed"), ("ui.confirm.direct", "你直接要求", "You asked directly"), ("ui.confirm.auto", "自动执行", "Automatic"),

        ("ui.notice.done", "已完成：{0}", "Done: {0}"), ("ui.notice.answered", "回答：{0}", "Answer: {0}"), ("ui.notice.failed", "没有完成：{0}", "Not finished: {0}"), ("ui.notice.yourself", "请你自己操作：{0}", "Please do this yourself: {0}"), ("ui.notice.question", "需要你回答", "A question for you"),
        ("ui.submit_failed", "没有提交成功", "That was not submitted"), ("ui.submit_failed_text", "你写的内容还在主界面的输入框里，可以再试一次。", "Your text is still in the main window. You can try again."),
        ("ui.notice.guide", "教我点哪里", "Show me where"), ("ui.notice.corrupt", "历史数据已损坏", "The history data was damaged"),
        ("ui.notice.corrupt_text", "已新建空白的历史。原来的文件保留在：{0}", "A new empty history was created. The old file was kept at: {0}"),
        ("ui.hotkey.title", "快捷键被占用", "Shortcut already in use"), ("ui.hotkey.text", "{0} 已被其他软件使用。请在设置中换一个。", "{0} is used by another app. Choose another one in Settings."),
    ];

    public static Dictionary<string, string> Zh => All.ToDictionary(t => t.Key, t => t.Zh);
    public static Dictionary<string, string> En => All.ToDictionary(t => t.Key, t => t.En);
}
