using System.IO;
using System.Threading;

namespace NexShell.Sftp.RemoteFs;

internal sealed class RemoteFsAtomicStore : IAtomicRemoteFileStore
{
    private readonly IRemoteFs _fs;

    public RemoteFsAtomicStore(IRemoteFs fs)
    {
        _fs = fs;
    }

    public bool Connected => _fs.Connected;
    // 三种后端都能 GetFileSize：一律校验上传字节数，杜绝截断被当成成功（S1 后端对等）。
    public bool VerifyUploadedSize => true;
    public bool SupportsAtomicOverwriteRename => _fs is ScpAdapter;
    public bool Exists(string path) => _fs.Exists(path);
    public long GetFileSize(string path) => _fs.GetFileSize(path);
    public uint? TryGetPosixMode(string path) => _fs.TryGetPosixMode(path);
    public bool TrySetPosixMode(string path, uint mode) => _fs.TrySetPosixMode(path, mode);
    public void Upload(Stream localStream, string remotePath, CancellationToken cancellationToken = default)
        => _fs.UploadFile(localStream, remotePath, 0, cancellationToken);
    public void Rename(string from, string to) => _fs.Rename(from, to);
    public void Delete(string path, bool isDir) => _fs.Delete(path, isDir);
}
