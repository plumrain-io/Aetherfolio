using System.Security.Cryptography;
using System.Text;

using Dalamud.Plugin.Services;

namespace Aetherfolio.Game;

/// <summary>从Lumina仓库版本、扩展和游戏语言产生不含本地身份的公共静态数据指纹。</summary>
public static class StaticGameDataFingerprint
{
    private const string IndexFormat = "aetherfolio-static-index-v1";

    public static string? Create(IDataManager data)
    {
        ArgumentNullException.ThrowIfNull(data);
        // 自定义数据文件可在相同客户端版本下改变物品关系，无法安全沿用公共缓存。
        if (data.HasModifiedGameDataFiles)
            return null;
        var repositories = data.GameData.Repositories.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => $"{x.Key}:{x.Value.Version}:{x.Value.ExpansionId}");
        var value = $"{IndexFormat};language={data.Language};{string.Join(';', repositories)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
}
