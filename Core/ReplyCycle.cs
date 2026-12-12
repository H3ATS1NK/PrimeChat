// Pure.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// Cycles through recent tell partners when Ctrl+R is pressed repeatedly within <see cref="CycleWindowMs"/>.
/// After a pause, restarts at index 0 (the most recent partner).
/// </summary>
public sealed class ReplyCycle
{
    public const long CycleWindowMs = 4000;

    private long lastAt = long.MinValue / 2;
    private int index = -1;

    public string? Next(IReadOnlyList<string>? partners, long nowMs)
    {
        if (partners == null || partners.Count == 0)
        {
            index = -1;
            return null;
        }
        if (nowMs - lastAt > CycleWindowMs || index < 0) index = 0;
        else index = (index + 1) % partners.Count;
        lastAt = nowMs;
        return partners[index];
    }

    public void Reset() => index = -1;
}
