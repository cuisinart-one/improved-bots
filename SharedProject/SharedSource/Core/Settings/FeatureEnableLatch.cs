#nullable enable

using System;

namespace ImprovedBots.Core.Settings;

/// <summary>
/// Round-latched feature enable flag. Mod Settings may change at any time, but
/// <see cref="Enabled"/> only updates at round start (and follows the setting immediately between rounds).
/// </summary>
public sealed class FeatureEnableLatch
{
    private readonly Func<bool> _readPending;
    private bool? _latched;
    private bool? _testOverride;

    public FeatureEnableLatch(Func<bool> readPending)
    {
        _readPending = readPending ?? throw new ArgumentNullException(nameof(readPending));
    }

    /// <summary>Current Mod Settings value (or test override), ignoring the round latch.</summary>
    public bool Pending => _testOverride ?? _readPending();

    /// <summary>Effective enablement for gameplay this round.</summary>
    public bool Enabled => _testOverride ?? _latched ?? _readPending();

    public void LatchForRound() => _latched = Pending;

    public void ClearRoundLatch() => _latched = null;

    public void SetOverrideForTesting(bool? enabled) => _testOverride = enabled;

    public void Reset()
    {
        _latched = null;
        _testOverride = null;
    }
}
