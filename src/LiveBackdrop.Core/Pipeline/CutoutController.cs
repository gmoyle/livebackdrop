using LiveBackdrop.Core.Config;

namespace LiveBackdrop.Core.Pipeline;

/// <summary>What is actually producing the cut-out right now.</summary>
public enum CutoutMethod
{
    /// <summary>Background removal is off.</summary>
    None,
    AiOnly,
    AiAndEmptyRoom,
    EmptyRoomOnly,
}

/// <summary>
/// Picks the cut-out method each frame. In <see cref="CutoutMode.Automatic"/>:
/// <list type="bullet">
/// <item>If no saved empty-room picture matches the room (camera moved, lights
/// changed), it uses the AI alone.</item>
/// <item>If one matches, it combines the AI with it, and measures how closely
/// the empty-room cut-out agrees with the AI.</item>
/// <item>Once they have agreed closely for a while, it drops the AI (the
/// expensive part) and uses the empty room alone, re-checking with the AI
/// every couple of seconds. Any disagreement brings the AI straight back.</item>
/// </list>
/// Pure logic with the clock passed in, so it can be tested exactly.
/// </summary>
public sealed class CutoutController
{
    public const double MismatchLimit = 0.15;     // room doesn't match above this…
    public const double MatchAgain = 0.08;        // …and matches again below this
    public const int MatchDelayMs = 2000;         // for this long, either way
    public const double AgreeToDropAi = 0.94;     // average agreement needed to drop the AI…
    public const int SamplesToDropAi = 12;        // …over at least this many AI frames
    public const double DisagreeToRestoreAi = 0.88;
    public const int CheckEveryMs = 2000;         // AI spot-check interval in empty-room-only mode
    public const int CheckFrames = 3;             // AI frames per spot-check (it needs a frame or two to warm up)

    private bool _roomMatches = true;
    private long _mismatchSince = -1, _matchSince = -1;
    private double _agreement;
    private int _samples;
    private bool _emptyRoomOnly;
    private long _lastCheck;
    private int _checkLeft;

    public CutoutMethod Method { get; private set; } = CutoutMethod.AiOnly;

    /// <summary>False once the room has stopped matching every saved empty-room picture.</summary>
    public bool RoomMatches => _roomMatches;

    /// <summary>Smoothed agreement between the AI and the empty-room cut-out (0-1).</summary>
    public double Agreement => _agreement;

    /// <param name="Measure">Compare the AI with the empty room on this frame and call <see cref="ReportAgreement"/>.</param>
    public readonly record struct Plan(bool RunAi, bool UsePlate, bool Measure = false);

    public void Reset()
    {
        _roomMatches = true;
        _mismatchSince = _matchSince = -1;
        DropConfidence();
    }

    private void DropConfidence()
    {
        _agreement = 0;
        _samples = 0;
        _emptyRoomOnly = false;
        _checkLeft = 0;
    }

    /// <summary>The best saved picture's mismatch (from <c>PlateMatcher.Score</c>).</summary>
    public void ReportMatch(long nowMs, double mismatch)
    {
        if (double.IsNaN(mismatch)) return; // can't judge this time
        if (mismatch > MismatchLimit)
        {
            _matchSince = -1;
            if (_mismatchSince < 0) _mismatchSince = nowMs;
            if (_roomMatches && nowMs - _mismatchSince >= MatchDelayMs) { _roomMatches = false; DropConfidence(); }
        }
        else if (mismatch < MatchAgain)
        {
            _mismatchSince = -1;
            if (_matchSince < 0) _matchSince = nowMs;
            if (!_roomMatches && nowMs - _matchSince >= MatchDelayMs) _roomMatches = true;
        }
        else { _mismatchSince = _matchSince = -1; }

        // The room is drifting: stop trusting the empty room alone straight away.
        if (mismatch >= MatchAgain && _emptyRoomOnly) DropConfidence();
    }

    /// <summary>Agreement (from <c>PlateMatcher.Agreement</c>) on a frame where both the AI and the empty room ran.</summary>
    public void ReportAgreement(double agreement)
    {
        if (_emptyRoomOnly)
        {
            if (agreement < DisagreeToRestoreAi) DropConfidence();
            else _agreement = _agreement * 0.5 + agreement * 0.5;
            return;
        }
        _agreement = _samples == 0 ? agreement : _agreement * 0.8 + agreement * 0.2;
        _samples++;
        if (_samples >= SamplesToDropAi && _agreement >= AgreeToDropAi) _emptyRoomOnly = true;
    }

    public Plan Next(long nowMs, CutoutMode mode, bool havePlate, bool aiAvailable)
    {
        Plan plan;
        switch (mode)
        {
            case CutoutMode.AiOnly:
                plan = new(true, false);
                break;
            case CutoutMode.AiAndEmptyRoom:
                plan = havePlate ? new(aiAvailable, true, aiAvailable) : new(true, false);
                break;
            case CutoutMode.EmptyRoomOnly:
                plan = havePlate ? new(false, true) : new(true, false);
                break;
            default: // Automatic
                if (!havePlate || !_roomMatches) { plan = new(true, false); break; }
                if (!aiAvailable) { plan = new(false, true); break; }
                if (_emptyRoomOnly)
                {
                    if (_checkLeft == 0 && nowMs - _lastCheck >= CheckEveryMs) _checkLeft = CheckFrames;
                    if (_checkLeft > 0)
                    {
                        _checkLeft--;
                        if (_checkLeft == 0) _lastCheck = nowMs;
                        plan = new(true, true, Measure: _checkLeft == 0);
                    }
                    else plan = new(false, true);
                    break;
                }
                plan = new(true, true, true);
                break;
        }

        Method = plan switch
        {
            { UsePlate: false } => CutoutMethod.AiOnly,
            { RunAi: true } when aiAvailable && !(mode == CutoutMode.Automatic && _emptyRoomOnly) => CutoutMethod.AiAndEmptyRoom,
            _ => CutoutMethod.EmptyRoomOnly,
        };
        return plan;
    }
}
