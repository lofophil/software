; OmniDeck's own Chinese texts. They are read after compiler:Default.isl, so anything missing here appears in English
; and does not stop the build. Written for this project, not copied from a translation of Inno Setup.

[LangOptions]
LanguageName=<4E2D><6587>
LanguageID=$0804
LanguageCodePage=936

[Messages]
SetupAppTitle=安装
SetupWindowTitle=安装 - %1
UninstallAppTitle=卸载
UninstallAppFullTitle=卸载 %1

InformationTitle=提示
ConfirmTitle=确认
ErrorTitle=错误

SetupLdrStartupMessage=将安装 %1。是否继续？
SetupAppRunningError=%1 正在运行。%n%n请先关闭它（托盘中有图标时，右键点击图标并选择“退出”），再点击“确定”继续；点击“取消”退出安装。
UninstallAppRunningError=%1 正在运行。%n%n请先关闭它（托盘中有图标时，右键点击图标并选择“退出”），再点击“确定”继续；点击“取消”退出卸载。

ExitSetupTitle=退出安装
ExitSetupMessage=安装还没有完成，现在退出不会安装这个软件。%n%n确定要退出吗？

ButtonBack=< 上一步(&B)
ButtonNext=下一步(&N) >
ButtonInstall=安装(&I)
ButtonOK=确定
ButtonCancel=取消
ButtonYes=是(&Y)
ButtonNo=否(&N)
ButtonFinish=完成(&F)
ButtonBrowse=浏览(&B)...
ButtonWizardBrowse=浏览(&R)...
ButtonNewFolder=新建文件夹(&M)

SelectLanguageTitle=选择安装语言
SelectLanguageLabel=选择安装时使用的语言。

ClickNext=点击“下一步”继续，点击“取消”退出安装。
BrowseDialogTitle=选择文件夹
BrowseDialogLabel=在列表中选择一个文件夹，再点击“确定”。
NewFolderName=新建文件夹

WelcomeLabel1=欢迎安装 [name]
WelcomeLabel2=将在这台电脑上安装 [name/ver]。%n%n建议先关闭其他程序。

WizardSelectDir=选择安装位置
SelectDirDesc=把 [name] 安装到哪里？
SelectDirLabel3=[name] 会安装到下面的文件夹。
SelectDirBrowseLabel=点击“下一步”继续。要换文件夹，请点击“浏览”。
DiskSpaceMBLabel=至少需要 [mb] MB 可用空间。
DiskSpaceGBLabel=至少需要 [gb] GB 可用空间。
InvalidPath=请输入带盘符的完整路径，例如：%n%nC:\APP
DirExistsTitle=文件夹已存在
DirExists=文件夹：%n%n%1%n%n已经存在。仍要安装到这里吗？
DiskSpaceWarningTitle=磁盘空间不足
DiskSpaceWarning=至少需要 %1 KB 可用空间，所选磁盘只有 %2 KB。%n%n仍要继续吗？

WizardSelectTasks=选择附加任务
SelectTasksDesc=还要做什么？
SelectTasksLabel2=选择安装 [name] 时要做的附加任务，再点击“下一步”。

WizardReady=准备安装
ReadyLabel1=可以开始安装 [name] 了。
ReadyLabel2a=点击“安装”开始；要修改设置，请点击“上一步”。
ReadyLabel2b=点击“安装”开始。
ReadyMemoDir=安装位置：
ReadyMemoTasks=附加任务：

WizardPreparing=正在准备安装
PreparingDesc=正在准备安装 [name]。
CannotContinue=安装不能继续。请点击“取消”退出。
ApplicationsFound=以下程序正在使用需要更新的文件。建议让安装程序自动关闭它们。
ApplicationsFound2=以下程序正在使用需要更新的文件。建议让安装程序自动关闭它们，安装完成后再重新打开。
CloseApplications=自动关闭这些程序(&A)
DontCloseApplications=不关闭这些程序(&D)
ErrorCloseApplications=有的程序没能自动关闭。请先手动关闭它们，再继续。

WizardInstalling=正在安装
InstallingLabel=正在安装 [name]，请稍候。

FinishedHeadingLabel=[name] 安装完成
FinishedLabelNoIcons=[name] 已经安装到这台电脑。
FinishedLabel=[name] 已经安装到这台电脑，可以从开始菜单打开。
ClickFinish=点击“完成”退出。
RunEntryExec=打开 %1

StatusCreateDirs=正在建立文件夹...
StatusExtractFiles=正在解压文件...
StatusCreateIcons=正在建立快捷方式...
StatusSavingUninstall=正在保存卸载信息...
StatusRunProgram=正在完成安装...
StatusRollback=正在撤销改动...

SetupAborted=安装没有完成。%n%n请解决问题后重新安装。
AbortRetryIgnoreSelectAction=选择操作
AbortRetryIgnoreRetry=重试(&T)
AbortRetryIgnoreIgnore=忽略错误并继续(&I)
AbortRetryIgnoreCancel=取消安装

ConfirmUninstall=确定要卸载 %1 吗？
UninstallStatusLabel=正在卸载 %1，请稍候。
UninstalledAll=%1 已经卸载。
UninstalledMost=%1 已经卸载。%n%n有些内容没能删除，可以手动删除。
WizardUninstalling=卸载状态
StatusUninstalling=正在卸载 %1...

[CustomMessages]
NameAndVersion=%1 %2
AdditionalIcons=附加快捷方式：
CreateDesktopIcon=在桌面建立快捷方式(&D)
LaunchProgram=打开 %1
UninstallProgram=卸载 %1
