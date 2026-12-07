using System.Reflection;

namespace Ocdup;

/// <summary>
/// 构建指纹（audit-2026-12-07 P1-13）：「客户端加载的是不是刚发布的构建」从猜变成一句话。
/// MVID 在 SDK 默认 Deterministic 构建下由源内容派生——同源同值、异源异值，可比对；
/// 单文件发布下不依赖 Assembly.Location（单文件程序集里它是空串），MVID 照常可取。
/// </summary>
internal static class BuildInfo
{
    public static string VersionShort()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    /// <summary>MVID 前 8 位——比对两份部署是否同一构建用（version 相同但内容不同的场景兜底）。</summary>
    public static string MvidShort() =>
        Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId.ToString("N")[..8];
}
