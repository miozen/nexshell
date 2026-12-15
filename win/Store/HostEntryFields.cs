namespace NexShell.Store;

/// <summary>
/// 主机条目中可由「新建/编辑主机」窗口修改的字段集合（S2：编辑回填漏字段）。
/// 不包含 Id：编辑已有主机必须保持 Id 稳定，否则历史/凭据会失联。
/// </summary>
public interface IHostEditable
{
    string Name { get; set; }
    string Host { get; set; }
    int Port { get; set; }
    string Username { get; set; }
    string Group { get; set; }
    string OsId { get; set; }
    string KeyPath { get; set; }
    string ProxyId { get; set; }
    int ConnectionType { get; set; }
}

/// <summary>把编辑窗口结果一次性回填到目标主机，避免逐个字段手抄时漏掉新字段。</summary>
public static class HostEntryFields
{
    public static void Apply(IHostEditable from, IHostEditable to)
    {
        to.Name = from.Name;
        to.Host = from.Host;
        to.Port = from.Port;
        to.Username = from.Username;
        to.Group = from.Group;
        to.OsId = from.OsId;
        to.KeyPath = from.KeyPath;
        to.ProxyId = from.ProxyId;
        to.ConnectionType = from.ConnectionType;
    }
}
