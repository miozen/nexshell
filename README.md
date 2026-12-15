# NexShell

Windows 原生 SSH / SFTP 客户端，个人自用项目。C# WPF + WebView2/xterm.js + SSH.NET，数据仅存本机，无服务端。

## Build

需要 .NET 10 SDK 与 Edge WebView2 Runtime。

```powershell
cd win
dotnet publish NexShell.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
```

测试：`dotnet test win/tests/NexShell.Tests.csproj -c Release`

CI 见 `.github/workflows/build.yml`；发布包仅在 tag 时生成。
