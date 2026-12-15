using System;
using System.Threading;
using System.Threading.Tasks;
using NexShell.Logging;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace NexShell.Sftp.RemoteFs;

/// <summary>
/// 自动探测可用协议并返回 IRemoteFs 实例。
/// 探测顺序：SftpClient → ProcSftpClient → ScpBackend。
/// </summary>
public static class RemoteFsFactory
{
    /// <summary>
    /// 连接远端并返回统一文件后端。
    /// 成功时返回 IRemoteFs 实例；全失败时抛 RemoteFsException。
    /// </summary>
    public static Task<IRemoteFs> Connect(TerminalSession session, CancellationToken cancellationToken = default)
        => Task.Run(() => ConnectSync(session, cancellationToken), cancellationToken);

    private static IRemoteFs ConnectSync(TerminalSession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!session.Connected) throw new RemoteFsException(RemoteFsError.NotConnected, "SSH 会话未连接");

        // Tier 1: SSH.NET SftpClient（最快，标准 OpenSSH 环境）
        SftpClient? sftp = null;
        try
        {
            sftp = session.CreateSftpClient();
            cancellationToken.ThrowIfCancellationRequested();
            Log.Info("RemoteFs: SFTP (SSH.NET) 已连接", "sftp");
            return new SftpAdapter(sftp);
        }
        catch (OperationCanceledException)
        {
            try { sftp?.Dispose(); } catch { }
            throw;
        }
        catch (SshConnectionException ex)
        {
            try { sftp?.Dispose(); } catch { }   // D-011：回落前释放失败的探测客户端
            Log.Warn($"RemoteFs: SFTP 不可用 ({ex.Message})，回落 exec sftp-server …", "sftp");
        }
        catch (Exception ex)
        {
            try { sftp?.Dispose(); } catch { }
            Log.Warn($"RemoteFs: SFTP 连接失败 ({ex.Message})，回落 exec sftp-server …", "sftp");
        }

        // Tier 2: ProcSftpClient（ssh exec sftp-server, 需要 openssh-sftp-server）
        // 配置了代理时禁止由系统 ssh.exe 绕过代理直连（WIN-BUG-013A），直接落至走代理的 ScpBackend。
        if (!session.HasConfiguredProxy)
        {
            ProcSftpClient? proc = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                proc = new ProcSftpClient();
                var err = proc.Connect(session.HostName, session.HostPort(), session.HostUser(), null, session.HostKeyPath());
                if (err == null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Log.Info("RemoteFs: SFTP (ssh exec) 已连接", "sftp");
                    return new ProcAdapter(proc);
                }
                proc.Dispose();
                Log.Warn($"RemoteFs: exec sftp 失败 ({err})，回落 SCP …", "sftp");
            }
            catch (OperationCanceledException)
            {
                try { proc?.Dispose(); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                try { proc?.Dispose(); } catch { }   // D-011：异常回落时不能遗留 sftp-server 子进程
                Log.Warn($"RemoteFs: exec sftp 异常 ({ex.Message})，回落 SCP …", "sftp");
            }
        }
        else
        {
            Log.Info("RemoteFs: 会话已配置代理，跳过直连 ssh exec sftp，回落代理通道 SCP …", "sftp");
        }

        // Tier 3: ScpBackend（SCP + shell, Dropbear 原生支持）
        cancellationToken.ThrowIfCancellationRequested();
        var scp = new ScpBackend(session);
        Log.Info("RemoteFs: SCP (Dropbear) 已启用", "sftp");
        return new ScpAdapter(scp);
    }
}
