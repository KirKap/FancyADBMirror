using System.Globalization;

namespace FancyADBMirror.Core;

public sealed record ScrcpyOptions(
    string Serial,
    int MaxSize,
    int MaxFps,
    int BitRateMbps,
    bool ViewOnly,
    string WindowTitle,
    bool AudioEnabled = false,
    WindowPlacementSettings? Placement = null);

public static class ScrcpyArguments
{
    /// <summary>Только просмотр видео: без управления (--no-control), без выключения экрана и без смены настроек телефона.</summary>
    public static IReadOnlyList<string> Build(ScrcpyOptions o, string? adbPath = null)
    {
        var args = new List<string>
        {
            "--serial", o.Serial,
            "--window-title=" + o.WindowTitle,
            "--video-bit-rate", o.BitRateMbps.ToString(CultureInfo.InvariantCulture) + "M",
        };
        if (!o.AudioEnabled) args.Add("--no-audio");
        if (o.MaxSize > 0) { args.Add("--max-size"); args.Add(o.MaxSize.ToString(CultureInfo.InvariantCulture)); }
        if (o.MaxFps > 0) { args.Add("--max-fps"); args.Add(o.MaxFps.ToString(CultureInfo.InvariantCulture)); }
        if (o.ViewOnly) args.Add("--no-control");
        var placement = WindowGeometry.Sanitize(o.Placement, 160, 160);
        if (placement is not null)
        {
            static string Px(double value) => Math.Round(value).ToString(CultureInfo.InvariantCulture);
            args.Add("--window-x"); args.Add(Px(placement.Left!.Value));
            args.Add("--window-y"); args.Add(Px(placement.Top!.Value));
            args.Add("--window-width"); args.Add(Px(placement.Width!.Value));
            args.Add("--window-height"); args.Add(Px(placement.Height!.Value));
        }
        return args;
    }
}
