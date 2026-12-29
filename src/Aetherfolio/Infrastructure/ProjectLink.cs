namespace Aetherfolio.Infrastructure;

/// <summary>关于页只允许打开固定项目地址，不从本地化文案或角色数据拼接链接。</summary>
internal sealed class ProjectLink
{
    private const string Repository = "https://github.com/plumrain-io/Aetherfolio";

    public static IReadOnlyList<ProjectLink> All
    {
        get;
    } = Array.AsReadOnly<ProjectLink>(
        [new("repository", ""), new("issues", "/issues"), new("releases", "/releases")]);

    public string Id
    {
        get;
    }
    public Uri Url
    {
        get;
    }

    private ProjectLink(string id, string path)
    {
        Id = id;
        Url = new Uri(Repository + path);
    }
}
