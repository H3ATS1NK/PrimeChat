using System;

namespace PrimeChat.Desktop;

/// <summary>Where the pop-out window was and how it was set; handed in at open and back at close (never shared live between threads).</summary>
internal sealed class PopoutPlace
{
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 560;
    public double Height { get; set; } = 720;
    public bool Maximized { get; set; }
    public bool AlwaysOnTop { get; set; }
    public string? LastTabId { get; set; }
    public int LastChannel { get; set; }

    public PopoutPlace Copy() => (PopoutPlace)MemberwiseClone();
}
