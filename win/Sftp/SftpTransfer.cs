using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace NexShell.Sftp;

/// <summary>
/// 智能打包传输（对齐 mac 版 SFTP/SFTPTransfer.swift，移植自老仓库 native-102）。
/// 阈值：8MB。触发条件：多项 / 目录 / 单个文件 ≥ 阈值。
/// 下载：远端 `tar -czf`（逐项 `-C 父目录 basename`，避免绝对路径进包）→ 下载压缩包 → 本地解压 → 两端清理临时包。
/// 上传：本地 `tar -czf` → 上传压缩包 → 远端 `tar -xzf` + 删包。
/// 本地打包/解包用 Windows 10 1803+ 自带的 bsdtar（`tar.exe`，System32 内置，支持 -c/-x/-z/-f/-C，与远端 GNU tar 参数兼容）。
/// </summary>
public static class SftpTransfer
{
    /// <summary>老仓库 TRANSFER_PACK_BYTES，与 mac 版 packThreshold 一致。</summary>
    public const long PackThreshold = 8 * 1024 * 1024;

    /// <summary>shell 单引号转义（与老仓库 shellQuote / mac quote(_:) 等价）。</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>是否需要打包：多项 / 含目录 / 单文件超阈值（对齐 mac shouldPack）。</summary>
    public static bool ShouldPack(int count, bool singleIsDir, long singleSize) =>
        count > 1 || (count == 1 && (singleIsDir || singleSize >= PackThreshold));

    /// <summary>构造远端打包命令：逐项 `-C 父目录 basename`；末尾回传 <c>__NEXSHELL_RC:&lt;code&gt;</c>
    /// （ssh.exec 只回 stdout 文本，不带 exit code；对齐 mac packCommand）。</summary>
    public static string PackCommand(string archive, IEnumerable<string> remotePaths)
    {
        var parts = remotePaths.Select(rp =>
        {
            var norm = rp.TrimEnd('/');
            var path = norm.Length == 0 ? "/" : norm;
            var slash = path.LastIndexOf('/');
            string baseName = slash >= 0 ? path[(slash + 1)..] : path;
            string parent = slash > 0 ? path[..slash] : "/";
            return $"-C {Quote(parent)} {Quote(baseName.Length == 0 ? path : baseName)}";
        });
        return $"tar -czf {Quote(archive)} {string.Join(" ", parts)} 2>&1; echo __NEXSHELL_RC:$?";
    }

    /// <summary>远端解压命令：解压后删临时包，并回传 tar 真实退出码（rm 不影响 RC；对齐 mac extractCommand）。</summary>
    public static string ExtractCommand(string archive, string remoteDir)
    {
        var arc = Quote(archive);
        var dst = Quote(remoteDir);
        return $"tar -xzf {arc} -C {dst} 2>&1; rc=$?; rm -f {arc}; echo __NEXSHELL_RC:$rc";
    }

    /// <summary>远端打包上传的安全落盘：先解压至唯一临时目录，再仅移动不存在冲突的顶层条目，任意 mv 失败立即置非 0 RC。</summary>
    public static string ExtractStagedCommand(string archive, string remoteDir, string stagingDir)
    {
        var arc = Quote(archive); var dst = Quote(remoteDir); var stage = Quote(stagingDir);
        return $"mkdir -p {stage}; tar -xzf {arc} -C {stage} 2>&1; rc=$?; " +
               $"if [ $rc -eq 0 ]; then " +
               $"for p in {stage}/* {stage}/.[!.]* {stage}/..?*; do " +
               $"[ -e \"$p\" ] || [ -L \"$p\" ] || continue; " +
               $"n=$(basename \"$p\"); " +
               $"if [ -e {dst}/\"$n\" ] || [ -L {dst}/\"$n\" ]; then echo \"SKIP:$n\"; " +
               $"else mv_err=$(mv \"$p\" {dst}/ 2>&1); mrc=$?; if [ $mrc -ne 0 ]; then rc=$mrc; echo \"MV_ERR:$n:$mv_err\"; break; fi; fi; " +
               $"done; fi; " +
               $"rm -rf {stage}; rm -f {arc}; echo __NEXSHELL_RC:$rc";
    }

    /// <summary>解析 ssh.exec 输出里的 <c>__NEXSHELL_RC:N</c>。
    /// 打包/解压路径<strong>必须</strong>有标记：空输出或无标记一律失败（旧「空=成功」会把未执行的 extract 当绿）。
    /// 兼容：非空无标记 → code=1 + 原文。</summary>
    public static (int code, string message) ParseRemoteRC(string output)
    {
        var trimmed = (output ?? "").Trim();
        var marker = "__NEXSHELL_RC:";
        var idx = trimmed.LastIndexOf(marker, StringComparison.Ordinal);
        if (idx >= 0)
        {
            var after = trimmed[(idx + marker.Length)..].Trim();
            var end = 0;
            if (after.Length > 0 && after[0] == '-') end = 1;
            while (end < after.Length && char.IsDigit(after[end])) end++;
            var numStr = after[..end];
            var msg = trimmed[..idx].Trim();
            if (int.TryParse(numStr, out var code)) return (code, msg);
            return (1, msg.Length == 0 ? trimmed : msg);
        }
        // 无标记：空（exec 失败/超时/未连接）与有文本都当失败，堵住假绿
        return (1, trimmed.Length == 0 ? "远端无 __NEXSHELL_RC 回执（命令未执行或通道失败）" : trimmed);
    }

    /// <summary>本地解压到目标目录。返回错误描述，null 表示成���。</summary>
    public static async Task<string?> ExtractLocalAsync(string archive, string intoDir, CancellationToken cancellationToken = default) =>
        await RunAsync("tar", new[] { "-xzf", archive, "-C", intoDir }, cancellationToken).ConfigureAwait(false);

    /// <summary>本地打包（多项 → 一个 .tar.gz）。逐项 <c>-C 父目录 basename</c>，支持跨目录多选（对齐 mac packLocal）。</summary>
    public static async Task<string?> PackLocalAsync(string archive, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0) return "无文件";
        var args = new List<string> { "-czf", archive };
        foreach (var raw in paths)
        {
            var p = raw.TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(p);
            var baseName = Path.GetFileName(p);
            if (string.IsNullOrEmpty(baseName)) return "无法确定文件名: " + raw;
            // Windows 根路径 GetDirectoryName 可能 null；回落盘符根或 .
            if (string.IsNullOrEmpty(parent)) parent = Path.GetPathRoot(p) is { Length: > 0 } root ? root.TrimEnd('\\', '/') : ".";
            args.Add("-C");
            args.Add(parent);
            args.Add(baseName);
        }
        return await RunAsync("tar", args.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> RunAsync(string exe, string[] args, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return "无法启动 tar";
            var errTask = p.StandardError.ReadToEndAsync();
            var outTask = p.StandardOutput.ReadToEndAsync();
            await Task.WhenAll(errTask, outTask).ConfigureAwait(false);
            try { await p.WaitForExitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { } throw; }
            if (p.ExitCode == 0) return null;
            var msg = (errTask.Result + outTask.Result).Trim();
            return msg.Length == 0 ? $"tar 退出码 {p.ExitCode}" : msg;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>生成唯一临时包名（GUID，避免时间戳碰撞）。</summary>
    public static string Stamp() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// 移动暂存文件或目录至目标路径；当跨 NTFS 卷（如 C:\Temp → D:\Downloads）导致 Move 失败时，
    /// 自动回退为保留结构的复制并清理源路径，避免打包下载跨盘崩溃。
    /// </summary>
    public static void MoveEntryWithCrossVolumeFallback(string source, string target, bool forceCopyFallback = false)
    {
        var isDir = Directory.Exists(source);
        var srcRoot = Path.GetPathRoot(Path.GetFullPath(source));
        var dstRoot = Path.GetPathRoot(Path.GetFullPath(target));
        var sameVolume = !forceCopyFallback
            && string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase);

        if (sameVolume)
        {
            try
            {
                if (isDir) Directory.Move(source, target);
                else File.Move(source, target);
                return;
            }
            catch (IOException)
            {
                // 若因跨挂载点/符号链接/卷边界仍抛 IOException，则走下方复制+清理回退。
            }
        }

        if (isDir)
        {
            CopyDirectoryRecursive(source, target);
            Directory.Delete(source, recursive: true);
        }
        else
        {
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.Copy(source, target, overwrite: true);
            File.Delete(source);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var destFile = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            var destSubDir = Path.Combine(targetDir, Path.GetFileName(dir));
            CopyDirectoryRecursive(dir, destSubDir);
        }
    }
}
