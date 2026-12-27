namespace Content.Server._WG.Numob;

public sealed partial class NumobSystem
{
    /// <summary>How often a mob's smash rate is worked out again, for a weapon picked up or dropped.</summary>
    private static readonly TimeSpan SmashRateRefresh = TimeSpan.FromSeconds(5);

    /// <summary>Works out the melee damage per second the mob deals with what it would swing, for path costs.</summary>
    private void RefreshSmashRate(EntityUid uid, NumobComponent ai, TimeSpan now)
    {
        if (now < ai.NextSmashRate)
            return;

        ai.NextSmashRate = now + SmashRateRefresh;
        ai.SmashRate = _meleeWeapon.TryGetWeapon(uid, out var weaponUid, out var weapon)
            ? _meleeWeapon.GetDamage(weaponUid, uid, weapon).GetTotal().Float()
              * _meleeWeapon.GetAttackRate(weaponUid, uid, weapon)
            : 0f;
    }
}
