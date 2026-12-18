; 蓝航 Lite · Windows 安装包脚本（Inno Setup 6）
;
; 用法（在仓库根目录）：
;   ISCC.exe installer\lanhang-lite.iss /DMyDistDir=dist\20261217-000000 /DMyAppVersion=1.0.0
;
; 产物：dist\LanhangLite-Setup-<版本>.exe
; 特性：单文件安装包、可自由选择安装目录、自带 .NET 与 Windows App SDK（安装即用）、
;       桌面与开始菜单快捷方式、标准卸载程序。

#ifndef MyDistDir
  #define MyDistDir "..\dist\latest"
#endif
#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef MyOutputDir
  #define MyOutputDir "..\dist"
#endif

[Setup]
; AppId 固定：升级安装时识别为同一应用，不会出现「两个蓝航 Lite」
AppId={{8F3A2C61-5B7D-4E29-9C14-2D6F0A8B7E31}
AppName=蓝航 Lite
AppVersion={#MyAppVersion}
AppVerName=蓝航 Lite {#MyAppVersion}
AppPublisher=Lanhang Lite Contributors
AppPublisherURL=https://github.com/Micheal-Reber/lanhang-lite-desktop
AppSupportURL=https://github.com/Micheal-Reber/lanhang-lite-desktop
DefaultDirName={autopf}\Lanhang Lite
DefaultGroupName=蓝航 Lite
DisableProgramGroupPage=yes
; 默认免管理员（装到用户目录也可）；想装 Program Files 时向导里可切换「为所有用户」
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#MyOutputDir}
OutputBaseFilename=LanhangLite-Setup-{#MyAppVersion}
SetupIconFile=..\src\Lanhang.Desktop\Assets\app.ico
UninstallDisplayIcon={app}\Lanhang.Desktop.exe
UninstallDisplayName=蓝航 Lite
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
; 向导界面没有官方简体中文语言文件（校园网取不到 GitHub），
; 这里覆盖关键消息，按钮与主要文案为中文
ButtonBack=< 上一步(&B)
ButtonNext=下一步(&N) >
ButtonBrowse=浏览(&R)...
ButtonCancel=取消
ButtonInstall=安装(&I)
ButtonClose=关闭(&C)
ButtonFinish=完成(&F)
ButtonYes=是(&Y)
ButtonNo=否(&N)
ButtonOK=确定
WelcomeLabel1=欢迎安装 [name]
WelcomeLabel2=此向导将引导你把 [name] 安装到你的电脑上。%n%n[Name] 是南昌航空大学「蓝航」的第三方 Windows 客户端（非官方）。
SelectDirLabel3=安装程序将把 [name] 安装到以下文件夹。
SelectDirBrowseLabel=点「下一步」继续；如需安装到其他文件夹，点「浏览」。
SelectStartMenuFolderLabel3=安装程序将在开始菜单中创建程序组。
ReadyLabel1=安装程序已准备好，即将开始安装 [name]。
ReadyLabel2a=点「安装」开始安装；或点「上一步」检查并修改设置。
InstallingLabel=正在安装 [name]，请稍候...
FinishedHeadingLabel=[name] 安装完成
FinishedLabelNoIcons=[name] 已安装到你的电脑上。
FinishedLabel=[name] 已安装到你的电脑上。点「完成」即可启动。
ConfirmUninstall=确定要完全移除 %1 及其所有组件吗？
UninstalledAll=%1 已成功从你的电脑上移除。

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加快捷方式："

[Files]
Source: "{#MyDistDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\蓝航 Lite"; Filename: "{app}\Lanhang.Desktop.exe"
Name: "{autodesktop}\蓝航 Lite"; Filename: "{app}\Lanhang.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Lanhang.Desktop.exe"; Description: "立即启动蓝航 Lite"; Flags: nowait postinstall skipifsilent
