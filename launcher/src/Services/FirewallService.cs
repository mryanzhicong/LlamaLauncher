using System.ComponentModel;
using System.Diagnostics;

namespace LlamaLauncher.Services;

public sealed class FirewallService
{
    public async Task<(bool Success, string Message)> AllowInboundPortAsync(int port)
    {
        if (port is < 1 or > 65535)
            return (false, $"无效端口：{port}");

        var ruleName = $"LlamaLauncher TCP {port}";
        // 先删旧同名规则再添加新入站规则，避免重复堆积
        var cmdArgs = $"/c netsh advfirewall firewall delete rule name=\"{ruleName}\" >nul 2>&1 & " +
                      $"netsh advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol=TCP localport={port} profile=private,domain";

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = cmdArgs,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        try
        {
            using var process = Process.Start(psi);
            if (process == null)
                return (false, "无法启动提权防火墙配置进程。");

            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? (true, $"已为 TCP 端口 {port} 添加 Windows 防火墙入站放行规则（{ruleName}）。")
                : (false, $"防火墙规则配置返回错误码 {process.ExitCode}。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "已取消管理员授权（UAC）。");
        }
        catch (Exception ex)
        {
            return (false, $"配置防火墙失败：{ex.Message}");
        }
    }
}
