namespace Content.Server.NPC.Systems;

/// <summary>Holds back NPCs woken while the HTN loop runs until it ends, as waking one mid-loop breaks the walk.</summary>
public sealed partial class NPCSystem
{
    private readonly List<EntityUid> _wgWakeLater = new();
    private bool _wgInHtnLoop;

    /// <summary>Queues the wake when the HTN loop is running.</summary>
    private bool WgWakeLater(EntityUid uid)
    {
        if (!_wgInHtnLoop)
            return false;

        _wgWakeLater.Add(uid);
        return true;
    }

    /// <summary>Runs the HTN loop, then wakes the NPCs it asked to wake.</summary>
    private void WgUpdateHtn(float frameTime)
    {
        _wgInHtnLoop = true;
        try
        {
            _htn.UpdateNPC(ref _count, _maxUpdates, frameTime);
        }
        finally
        {
            _wgInHtnLoop = false;
            foreach (var uid in _wgWakeLater)
            {
                // One that fell in the same loop was put to sleep since.
                if (!TerminatingOrDeleted(uid) && !_mobState.IsIncapacitated(uid))
                    WakeNPC(uid);
            }

            _wgWakeLater.Clear();
        }
    }
}
