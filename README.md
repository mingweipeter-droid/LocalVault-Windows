# LocalVault Windows

Windows 本地加密资料管理工具。支持从文本、Excel 和银行卡照片提取字段，在确认页核对后再保存。项目处于试用阶段，尚未经过独立安全审计。

[开发过程、源码导航与测试记录](DEVELOPMENT.md) · [MIT 许可证](LICENSE)

## 快速开始

在 Windows 上安装 PowerShell 7，确认系统具备 .NET Framework 4.8、WPF 及 Windows OCR 组件。在项目根目录运行以下命令。

~~~powershell
pwsh -NoProfile -File .\source\build.ps1
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
.\source\LocalVault.exe
~~~

首次启动时设置主密码。程序使用当前 Windows 账户的本地资料库。若电脑已装有本应用，请先备份，开发测试建议使用单独的 Windows 账户。

## 用虚构数据试用

将以下内容粘贴到主界面，按 Ctrl+Enter，检查是否识别为一条 Outlook 邮箱记录。

~~~text
Outlook:
demo@example.com
姓名：Example User
城市：Sample City
邮编：01234
~~~

## 使用边界

- 系统 OCR 和照片质量会影响识别结果。保存前请逐项核对。
- 备份恢复需要原主密码。请将加密备份另存到可靠位置。
- 反馈问题时只提供脱敏的复现步骤和虚构数据。请勿上传真实卡片、账号密码、资料库或截图中的个人信息。
- ExcelDataReader 和 ExcelNumberFormat 的授权文件随依赖保存在 source/excelLib 中。
