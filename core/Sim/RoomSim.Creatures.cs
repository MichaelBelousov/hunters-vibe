using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public sealed partial class RoomSim
{
    void Think(CreatureEnt c)
    {
        SpeciesInfo info = c.Info;
        c.T -= Dt;
        c.HitCool -= Dt;
        c.Provoked = MathF.Max(0, c.Provoked - Dt);
        c.Reveal = MathF.Max(0, c.Reveal - Dt);
        if (c.Stun <= 0)
        {
            if (_tick % 10 == c.Id % 10) Acquire(c, info);
            switch (c.Species)
            {
                case Species.Skitter: Skitter(c, info); break;
                case Species.Bulwark: Bulwark(c, info); break;
                case Species.VoltJelly: VoltJelly(c, info); break;
                case Species.Burrower: Burrower(c, info); break;
                case Species.Emberback: Emberback(c, info); break;
                case Species.Rimewing: Rimewing(c, info); break;
                case Species.Stalker: Stalker(c, info); break;
                case Species.Sentry: Sentry(c, info); break;
                case Species.Mosshorn: Mosshorn(c, info); break;
                case Species.Eel: Eel(c, info); break;
                case Species.Phage: Phage(c, info); break;
            }
        }
        else if (info.Flies) c.Vel *= 0.92f;
        Integrate(c, info);
    }

    void Acquire(CreatureEnt c, SpeciesInfo info)
    {
        if (c.Target is { Dead: false } t && c.Provoked > 0 && Vector2.Distance(t.Pos, c.Pos) < info.Sight * 2.5f) return;
        c.Target = null;
        if (info.Temper != Temper.Hostile) return;
        float best = info.Sight;
        foreach (PlayerEnt p in Players)
        {
            float d = Vector2.Distance(p.Pos, c.Pos);
            if (p.Dead || d >= best || !Sees(c.Pos, p.Pos)) continue;
            best = d;
            c.Target = p;
        }
    }

    void Integrate(CreatureEnt c, SpeciesInfo info)
    {
        bool swim = Body.CellAt(Grid, c.Pos).Fluid == Fluid.Water;
        if (!info.Flies || (c.Species == Species.Eel && !swim) || c.Frozen > 0)
        {
            c.Vel.Y = MathF.Min(300, c.Vel.Y + (swim ? 250 : 800) * Dt);
            if (swim) c.Vel.Y = MathF.Min(c.Vel.Y, 50);
        }
        Hit h = Body.Move(Grid, ref c.Pos, ref c.Vel, c.Half, Dt, c.Ground && c.Vel.Y >= 0, false, GateFilter.Closed);
        c.Ground = (h & Hit.Floor) != 0;
        c.Jumped = !c.Ground && c.Jumped;
        if ((h & Hit.Wall) != 0) OnWall(c, h);
        if (c.Ground && c.State != AiState.Attack) c.Vel.X *= c.Stun > 0 ? 0.8f : 1f;
        Contain(c);
    }

    void OnWall(CreatureEnt c, Hit h)
    {
        if (c.Species == Species.Bulwark && c.State == AiState.Attack)
        {
            c.State = AiState.Recover;
            c.T = 0.6f;
            c.Stun = 1.4f;
            Emit(FxKind.Dust, c.Pos, new Vector2(c.Left ? -1 : 1, 0));
            int x = (int)((c.Pos.X + ((h & Hit.Right) != 0 ? c.Half.X + 4 : -c.Half.X - 4)) / T);
            for (int y = (int)((c.Pos.Y - c.Half.Y) / T); y <= (int)((c.Pos.Y + c.Half.Y - 1) / T); y++) ChipTile(x, y, 200, DamageType.Blast);
            return;
        }
        if (c.State == AiState.Idle) c.Left = !c.Left;
        else if (c.Ground && !c.Info.Flies && c.Target != null) c.Vel.Y = -250;
    }

    void Walk(CreatureEnt c, float speed)
    {
        float want = c.Left ? -speed : speed;
        c.Vel.X = PlayerMove.Approach(c.Vel.X, want, 500 * Dt);
    }

    bool CliffAhead(CreatureEnt c)
    {
        int x = (int)((c.Pos.X + (c.Left ? -c.Half.X - 3 : c.Half.X + 3)) / T), y = (int)((c.Pos.Y + c.Half.Y + 2) / T);
        for (int k = 0; k < 4; k++)
        {
            Cell cell = Grid.At(x, y + k);
            if (cell.Fluid == Fluid.Lava) return true;
            if (cell.Mat != Mat.Empty) return false;
        }
        return true;
    }

    bool FireAhead(CreatureEnt c)
    {
        int x = (int)((c.Pos.X + (c.Left ? -14 : 14)) / T), y = (int)((c.Pos.Y + c.Half.Y - 2) / T);
        return Grid.At(x, y).Fire > 0 || Grid.At(x + (c.Left ? -1 : 1), y).Fire > 0;
    }

    void Wander(CreatureEnt c, float speed)
    {
        c.State = AiState.Idle;
        if (c.T <= 0)
        {
            c.T = Rng.Range(1f, 3.5f);
            c.Shots = Rng.Range(0, 3);
            if (Rng.Chance(0.4f)) c.Left = !c.Left;
        }
        if (c.Ground && CliffAhead(c)) c.Left = !c.Left;
        if (c.Shots == 0) c.Vel.X *= 0.85f;
        else Walk(c, speed);
    }

    void Hover(CreatureEnt c, Vector2 goal, float speed, float gain = 0.05f)
    {
        Vector2 d = goal - c.Pos;
        float len = d.Length();
        Vector2 want = len < 3 ? Vector2.Zero : d / len * MathF.Min(speed, len * 3);
        c.Vel = Vector2.Lerp(c.Vel, want, gain);
    }

    void Drift(CreatureEnt c, float speed) =>
        Hover(c, c.Home + new Vector2(MathF.Sin(c.Age * 0.5f + c.Id) * 40, MathF.Sin(c.Age * 0.9f + c.Id * 2) * 14), speed);

    /// Touch damage against the current target and any player.
    bool Bite(CreatureEnt c, float dmg, DamageType type, float knock, float cool = 0.7f)
    {
        if (c.HitCool > 0) return false;
        foreach (Ent e in Ents)
        {
            if (e == c || e.Dead || !(e is PlayerEnt || e == c.Target) || !e.Overlaps(c.Pos, c.Half + new Vector2(2, 2))) continue;
            c.HitCool = cool;
            Hurt(e, dmg * (c.Elite ? 1.4f : 1), type, c, new Vector2(MathF.Sign(e.Pos.X - c.Pos.X) * knock, -knock * 0.6f));
            return true;
        }
        return false;
    }

    static void Face(CreatureEnt c, Ent t) => c.Left = t.Pos.X < c.Pos.X;
    static float Gap(CreatureEnt c, Ent t) => Vector2.Distance(c.Pos, t.Pos);

    /// Pack hunter: rushes in and leaps. Will not cross fire.
    void Skitter(CreatureEnt c, SpeciesInfo i)
    {
        if (c.Target is not { } t) { Wander(c, i.Speed * 0.5f); return; }
        switch (c.State)
        {
            case AiState.Windup:
                c.Vel.X *= 0.8f;
                if (c.T > 0) return;
                Face(c, t);
                c.Vel = new Vector2((c.Left ? -1 : 1) * Math.Clamp(MathF.Abs(t.Pos.X - c.Pos.X) * 2.4f, 90, 210), -215);
                c.State = AiState.Attack;
                c.T = 0.8f;
                return;
            case AiState.Attack:
                Bite(c, i.Damage, DamageType.Kinetic, 90);
                if (c.T <= 0 || (c.Ground && c.T < 0.6f)) (c.State, c.T) = (AiState.Recover, 0.5f);
                return;
            case AiState.Recover when c.T > 0:
                c.Vel.X *= 0.9f;
                return;
        }
        c.State = AiState.Chase;
        Face(c, t);
        if (FireAhead(c))
        {
            c.Vel.X = c.Left ? 40 : -40;
            return;
        }
        Walk(c, i.Speed);
        if (Gap(c, t) < 62 && c.Ground) (c.State, c.T) = (AiState.Windup, 0.28f);
    }

    /// Armoured from the front. Charges until it hits something, and hitting a wall stuns it.
    void Bulwark(CreatureEnt c, SpeciesInfo i)
    {
        if (c.Target is not { } t) { Wander(c, i.Speed * 0.6f); return; }
        switch (c.State)
        {
            case AiState.Windup:
                c.Vel.X *= 0.8f;
                if (c.T <= 0) (c.State, c.T) = (AiState.Attack, 1.6f);
                return;
            case AiState.Attack:
                c.Vel.X = c.Left ? -215 : 215;
                Bite(c, i.Damage, DamageType.Kinetic, 230, 1.2f);
                if (c.T <= 0) (c.State, c.T) = (AiState.Recover, 1.1f);
                return;
            case AiState.Recover when c.T > 0:
                c.Vel.X *= 0.9f;
                return;
        }
        if (c.State != AiState.Chase) (c.State, c.T) = (AiState.Chase, 0.7f);
        if (c.T <= 0) Face(c, t);
        Walk(c, i.Speed);
        if (c.T <= 0 && Gap(c, t) < 170 && MathF.Abs(t.Pos.Y - c.Pos.Y) < 40) (c.State, c.T) = (AiState.Windup, 0.6f);
    }

    /// Placid until struck, then drifts in and discharges. Floating over water it electrifies the whole pool.
    void VoltJelly(CreatureEnt c, SpeciesInfo i)
    {
        if (c.State == AiState.Windup)
        {
            c.Vel *= 0.9f;
            if (c.T > 0) return;
            Emit(FxKind.Pulse, c.Pos, new Vector2(54, 0), 0);
            foreach (Ent e in Ents.ToArray())
                if (e != c && e is PlayerEnt or CreatureEnt { Species: not Species.VoltJelly } && Vector2.Distance(e.Pos, c.Pos) < 54 && Sees(c.Pos, e.Pos))
                    Hurt(e, i.Damage, DamageType.Shock, c, Vector2.Zero);
            Electrify(c.Pos + new Vector2(0, c.Half.Y + 4), i.Damage, c);
            (c.State, c.T) = (AiState.Recover, 1.8f);
            return;
        }
        if (c.Target is not { } t) { c.State = AiState.Idle; Drift(c, i.Speed); return; }
        Hover(c, t.Pos + new Vector2(0, -14), i.Speed * 1.9f);
        if (c.T <= 0 && Gap(c, t) < 46) (c.State, c.T) = (AiState.Windup, 0.55f);
    }

    /// Tunnels unseen beneath soft ground and erupts underfoot. Bare metal keeps it on the surface.
    void Burrower(CreatureEnt c, SpeciesInfo i)
    {
        Mat under = Grid.At((int)(c.Pos.X / T), (int)((c.Pos.Y + c.Half.Y + 3) / T)).Mat;
        bool soft = under is Mat.Rock or Mat.Dirt or Mat.Moss or Mat.Ice or Mat.Flesh;
        if (c.Hidden && c.Ground && !soft) c.Hidden = false;
        if (c.Target is not { } t)
        {
            if (c.Ground && soft && c.State != AiState.Attack) c.Hidden = true;
            Wander(c, 18);
            return;
        }
        switch (c.State)
        {
            case AiState.Windup:
                c.Vel.X *= 0.7f;
                if (_tick % 5 == 0) Emit(FxKind.Dust, c.Pos + new Vector2(0, c.Half.Y));
                if (c.T > 0) return;
                c.Hidden = false;
                c.Vel = new Vector2((t.Pos.X - c.Pos.X) * 0.9f, -285);
                Emit(FxKind.Dust, c.Pos + new Vector2(0, c.Half.Y));
                (c.State, c.T) = (AiState.Attack, 0.9f);
                return;
            case AiState.Attack:
                Bite(c, i.Damage, DamageType.Kinetic, 150);
                if (c.T <= 0 && c.Ground) (c.State, c.T) = (AiState.Recover, 1.7f);
                return;
            case AiState.Recover when c.T > 0:
                c.Vel.X *= 0.85f;
                Bite(c, i.Damage * 0.5f, DamageType.Kinetic, 90);
                return;
        }
        c.State = AiState.Chase;
        if (soft && c.Ground) c.Hidden = true;
        Face(c, t);
        Walk(c, c.Hidden ? i.Speed : i.Speed * 0.5f);
        if (MathF.Abs(t.Pos.X - c.Pos.X) < 14 && MathF.Abs(t.Pos.Y - c.Pos.Y) < 70 && c.Ground) (c.State, c.T) = (AiState.Windup, 0.45f);
    }

    /// Grazes on heat. Lobs embers when angered and detonates on death unless it was soaked first.
    void Emberback(CreatureEnt c, SpeciesInfo i)
    {
        if (c.Target is not { } t) { Wander(c, i.Speed); return; }
        Face(c, t);
        if (c.State == AiState.Windup)
        {
            c.Vel.X *= 0.8f;
            if (c.T > 0) return;
            for (int k = 0; k < 3; k++)
            {
                float dx = t.Pos.X - c.Pos.X + Rng.Range(-26f, 26f), time = 0.8f;
                Shoot(c, ShotKind.Ember, c.Pos - new Vector2(0, 8), new Vector2(dx / time, (t.Pos.Y - c.Pos.Y) / time - 0.5f * 480 * time), i.Damage, DamageType.Fire, 3, 480);
            }
            (c.State, c.T) = (AiState.Recover, 1.7f);
            return;
        }
        float gap = Gap(c, t);
        if (gap > 110) Walk(c, i.Speed * 1.4f);
        else c.Vel.X *= 0.85f;
        if (c.T <= 0 && gap < 170) (c.State, c.T) = (AiState.Windup, 0.5f);
    }

    /// Circles overhead, dives, and sheds ice that freezes any water it lands in.
    void Rimewing(CreatureEnt c, SpeciesInfo i)
    {
        if (c.Target is not { } t) { c.State = AiState.Idle; Drift(c, i.Speed * 0.5f); return; }
        Face(c, t);
        switch (c.State)
        {
            case AiState.Windup:
                c.Vel *= 0.85f;
                if (c.T > 0) return;
                c.Vel = Vector2.Normalize(t.Pos - c.Pos + new Vector2(0, 4)) * 250;
                (c.State, c.T) = (AiState.Attack, 0.7f);
                return;
            case AiState.Attack:
                if (Bite(c, i.Damage, DamageType.Cold, 90)) c.T = 0;
                if (c.T <= 0) (c.State, c.T) = (AiState.Recover, 1.1f);
                return;
        }
        Hover(c, t.Pos + new Vector2(MathF.Sin(c.Age * 1.3f + c.Id) * 56, -62), i.Speed, 0.07f);
        if (c.T > 0) return;
        if (Rng.Chance(0.5f)) (c.State, c.T) = (AiState.Windup, 0.35f);
        else
        {
            for (int k = -1; k <= 1; k++)
                Shoot(c, ShotKind.IceShard, c.Pos, Vector2.Normalize(t.Pos - c.Pos + new Vector2(k * 24, 0)) * 190, i.Damage * 0.6f, DamageType.Cold, 1.5f);
            c.T = 1.5f;
        }
    }

    /// Cloaked ambusher that strikes from behind and slips away. Shock shorts out the cloak; lasers slide off.
    void Stalker(CreatureEnt c, SpeciesInfo i)
    {
        c.Hidden = c.Reveal <= 0 && c.Burn <= 0 && c.State is not (AiState.Attack or AiState.Windup or AiState.Recover);
        if (c.Target is not { } t) { Wander(c, i.Speed * 0.35f); return; }
        bool seen = t.Left == c.Pos.X < t.Pos.X;
        switch (c.State)
        {
            case AiState.Windup:
                c.Vel.X *= 0.7f;
                if (c.T > 0) return;
                Face(c, t);
                c.Vel = new Vector2(c.Left ? -270 : 270, -150);
                (c.State, c.T) = (AiState.Attack, 0.6f);
                return;
            case AiState.Attack:
                Bite(c, i.Damage, DamageType.Blade, 130, 1);
                if (c.T <= 0) (c.State, c.T) = (AiState.Recover, 1.6f);
                return;
            case AiState.Recover when c.T > 0:
                c.Left = t.Pos.X > c.Pos.X;
                Walk(c, i.Speed * 1.3f);
                return;
        }
        if (c.State != AiState.Chase) (c.State, c.T) = (AiState.Chase, 2.2f);
        Face(c, t);
        float gap = Gap(c, t);
        if (gap < 84 && c.Ground && (!seen || gap < 50 || c.T <= 0)) (c.State, c.T) = (AiState.Windup, 0.32f);
        else if (gap > 70 || !seen) Walk(c, i.Speed);
        else c.Vel.X *= 0.9f;
    }

    /// Abandoned base security. Holds range and fires bursts; shock knocks it out of the air.
    void Sentry(CreatureEnt c, SpeciesInfo i)
    {
        if (c.Target is not { } t) { c.State = AiState.Idle; Drift(c, i.Speed * 0.5f); return; }
        Face(c, t);
        Vector2 away = c.Pos - t.Pos;
        away = away.LengthSquared() < 1 ? new Vector2(1, 0) : Vector2.Normalize(away);
        Hover(c, t.Pos + new Vector2(MathF.Sign(away.X) * 96, -36 + MathF.Sin(c.Age * 2 + c.Id) * 12), i.Speed, 0.06f);
        if (c.State == AiState.Attack)
        {
            if (c.T > 0) return;
            Vector2 aim = Vector2.Normalize(t.Pos - c.Pos);
            Shoot(c, ShotKind.Bolt, c.Pos + aim * 8, aim * 230, i.Damage, DamageType.Energy, 1.5f);
            Emit(FxKind.Muzzle, c.Pos + aim * 8, aim);
            c.T = 0.13f;
            if (--c.Shots <= 0) (c.State, c.T) = (AiState.Chase, 1.7f);
            return;
        }
        if (c.State == AiState.Windup)
        {
            if (c.T <= 0) (c.State, c.Shots) = (AiState.Attack, c.Elite ? 6 : 3);
            return;
        }
        c.State = AiState.Chase;
        if (c.T <= 0 && Sees(c.Pos, t.Pos)) (c.State, c.T) = (AiState.Windup, 0.4f);
    }

    /// Herd grazer. Hurt one and the whole herd lowers its horns.
    void Mosshorn(CreatureEnt c, SpeciesInfo i)
    {
        if (c.Target is not { } t) { Wander(c, i.Speed * 0.5f); return; }
        switch (c.State)
        {
            case AiState.Windup:
                c.Vel.X = c.Left ? 18 : -18;
                if (c.T <= 0) (c.State, c.T) = (AiState.Attack, 0.55f);
                return;
            case AiState.Attack:
                c.Vel.X = c.Left ? -185 : 185;
                if (Bite(c, i.Damage, DamageType.Kinetic, 190) || c.T <= 0) (c.State, c.T) = (AiState.Recover, 1.2f);
                return;
            case AiState.Recover when c.T > 0:
                c.Vel.X *= 0.9f;
                return;
        }
        c.State = AiState.Chase;
        Face(c, t);
        Walk(c, i.Speed * 1.3f);
        if (Gap(c, t) < 80 && c.Ground) (c.State, c.T) = (AiState.Windup, 0.4f);
    }

    /// Lightning fast in water and helpless out of it.
    void Eel(CreatureEnt c, SpeciesInfo i)
    {
        Cell cell = Body.CellAt(Grid, c.Pos);
        if (cell.Fluid != Fluid.Water)
        {
            c.State = AiState.Recover;
            if (c.Ground) c.Vel = new Vector2(Rng.Range(-60f, 60f), -130);
            c.Hp -= 3 * Dt;
            if (c.Hp <= 0) Kill(c, null);
            return;
        }
        Vector2 goal = c.Home + new Vector2(MathF.Sin(c.Age * 0.7f + c.Id) * 50, MathF.Sin(c.Age + c.Id) * 6);
        bool hunting = c.Target is { Wet: > 0 };
        c.State = hunting ? AiState.Attack : AiState.Idle;
        if (hunting)
        {
            goal = c.T > 0 ? c.Pos + c.Vel : c.Target!.Pos;
            if (Bite(c, i.Damage, DamageType.Kinetic, 60, 0.9f)) c.T = 0.7f;
        }
        Hover(c, goal, hunting ? i.Speed : 40, 0.08f);
        int aheadY = (int)((c.Pos.Y + c.Vel.Y * 0.05f - c.Half.Y) / T);
        if (c.Vel.Y < 0 && Grid.At((int)(c.Pos.X / T), aheadY).Fluid != Fluid.Water) c.Vel.Y = 0;
        if (MathF.Abs(c.Vel.X) > 4) c.Left = c.Vel.X < 0;
    }

    /// The ship's immune system. Ignores hunters until the ship is cut, then swarms, latches on and feeds.
    void Phage(CreatureEnt c, SpeciesInfo i)
    {
        if (c.Target is not { } t) { c.State = AiState.Idle; Drift(c, i.Speed * 0.4f); return; }
        Face(c, t);
        if (c.State == AiState.Recover && c.T > 0)
        {
            c.Vel *= 0.96f;
            return;
        }
        c.State = Gap(c, t) < 40 ? AiState.Attack : AiState.Chase;
        Hover(c, t.Pos + new Vector2(MathF.Sin(c.Age * 5 + c.Id) * 12, MathF.Cos(c.Age * 4 + c.Id) * 10), i.Speed, 0.08f);
        if (!Bite(c, i.Damage, DamageType.Kinetic, 30, 0.6f)) return;
        c.Hp = MathF.Min(c.MaxHp, c.Hp + 5);
        if (++c.Shots % 4 != 0) return;
        c.Vel = Vector2.Normalize(c.Pos - t.Pos + new Vector2(0.01f, -8)) * 160;
        (c.State, c.T) = (AiState.Recover, 0.9f);
    }

    void SpawnBoss(Vector2 feet)
    {
        var at = new Vector2(feet.X, 15 * T);
        Add(new BossEnt { Kind = EntKind.Boss, Pos = at, Half = new Vector2(15, 15), Hp = 1100, MaxHp = 1100, Move = BossMove.Dormant });
        float cx = feet.X - 4;
        Vector2[] banks = { new(cx - 74, 13 * T), new(cx, 7 * T), new(cx + 74, 13 * T) };
        for (int i = 0; i < banks.Length; i++)
            Add(new Ent { Kind = EntKind.Bank, Sub = (byte)i, Pos = banks[i], Half = new Vector2(10, 12), Hp = 200, MaxHp = 200 });
    }

    static readonly BossMove[][] Scripts =
    {
        new[] { BossMove.Fan, BossMove.Floor, BossMove.Fan, BossMove.Drones },
        new[] { BossMove.Beam, BossMove.Fan, BossMove.Floor, BossMove.Seekers, BossMove.Drones },
        new[] { BossMove.Beam, BossMove.Seekers, BossMove.Floor, BossMove.Fan },
    };

    public static float BeamAngle(int step, float t) => (step & 1) == 0 ? MathF.PI * (0.06f + 0.88f * t) : MathF.PI * (0.94f - 0.88f * t);
    public const float BeamTime = 3.2f, FloorTime = 2.2f;

    void TickBoss(BossEnt b)
    {
        bool owner = Players.Any(p => !p.Dead && _host.IsWorldOwner(this, p));
        if (b.Move == BossMove.Dormant)
        {
            if (!owner) return;
            (b.Move, b.T) = (BossMove.Idle, 2);
            foreach (PlayerEnt p in Players) _host.Notify(p, "THE LEDGER IS AWAKE");
            return;
        }
        if (!owner)
        {
            b.Move = BossMove.Dormant;
            b.Hp = MathF.Min(b.MaxHp, b.Hp + b.MaxHp * 0.25f);
            return;
        }
        int banks = Ents.Count(e => e.Kind == EntKind.Bank && !e.Dead);
        int phase = banks > 0 ? 1 : b.Hp > b.MaxHp * 0.4f ? 2 : 3;
        if (phase != b.Phase)
        {
            b.Phase = phase;
            Emit(FxKind.Pulse, b.Pos, new Vector2(120, 0), 0);
            foreach (PlayerEnt p in Players) _host.Notify(p, phase == 2 ? "SHUTTER DOWN: HIT THE CORE" : "LEDGER: OVERDRAWN");
        }
        b.Open = phase > 1;
        b.T -= Dt;
        var targets = Players.Where(p => !p.Dead).ToList();
        if (targets.Count == 0) return;
        PlayerEnt t = targets[(b.Step + _tick / 60) % targets.Count];

        switch (b.Move)
        {
            case BossMove.Idle:
                if (b.T > 0) return;
                BossMove[] script = Scripts[phase - 1];
                b.Move = script[b.Step++ % script.Length];
                b.T = b.Move switch { BossMove.Beam => BeamTime, BossMove.Floor => FloorTime, BossMove.Fan => 1.4f, _ => 0.8f };
                return;
            case BossMove.Fan:
                if (_tick % (phase == 3 ? 16 : 24) != 0) break;
                float a = MathF.Atan2(t.Pos.Y - b.Pos.Y, t.Pos.X - b.Pos.X);
                int n = phase == 1 ? 1 : 2;
                for (int k = -n; k <= n; k++)
                    Shoot(b, ShotKind.Orb, b.Pos, new Vector2(MathF.Cos(a + k * 0.24f), MathF.Sin(a + k * 0.24f)) * 125, 11, DamageType.Energy, 4);
                break;
            case BossMove.Floor:
                TickFloor(b);
                break;
            case BossMove.Beam:
                TickSweep(b);
                break;
            case BossMove.Seekers:
                if (_tick % 12 == 0) Shoot(b, ShotKind.Seeker, b.Pos - new Vector2(0, 14), new Vector2(Rng.Range(-90f, 90f), -80), 15, DamageType.Blast, 5);
                break;
            case BossMove.Drones:
                if (b.T < 0.4f && b.T + Dt >= 0.4f && Ents.Count(e => e is CreatureEnt) < 2 + phase)
                    for (int s = -1; s <= 1; s += 2)
                    {
                        CreatureEnt d = SpawnCreature(Species.Sentry, b.Pos + new Vector2(s * 40, 10));
                        d.Hp = d.MaxHp = 40;
                        Emit(FxKind.Teleport, d.Pos);
                    }
                break;
        }
        if (b.T <= 0) (b.Move, b.T) = (BossMove.Idle, phase == 3 ? 0.5f : 1.1f);
    }

    /// Alternating floor plates charge up and then discharge. Water on the floor carries the charge everywhere.
    void TickFloor(BossEnt b)
    {
        bool live = b.T < 0.9f;
        float floor = RoomBuilder.FloorRow * T;
        if (_tick % 4 == 0)
            for (int i = 0; i < 6; i++)
            {
                if ((i + b.Step) % 2 != 0) continue;
                float x = 8 * T + i * 8 * T;
                Emit(live ? FxKind.Arc : FxKind.Warn, new Vector2(x, floor - 2), new Vector2(x + 8 * T, floor - 2), 1);
                if (live && Rng.Chance(0.2f)) Electrify(new Vector2(x + 32, floor - 4), 4, b);
            }
        if (!live) return;
        foreach (PlayerEnt p in Players)
            if (p.Pos.Y + p.Half.Y > floor - 6 && ((int)((p.Pos.X - 8 * T) / (8 * T)) + b.Step) % 2 == 0 && p.Pos.X > 8 * T)
                Hurt(p, 30 * Dt, DamageType.Shock, b, Vector2.Zero);
    }

    void TickSweep(BossEnt b)
    {
        float t = 1 - b.T / BeamTime;
        bool live = t > 0.22f;
        float sweep = live ? (t - 0.22f) / 0.78f : 0;
        for (int k = 0; k < (b.Phase == 3 ? 2 : 1); k++)
        {
            float a = BeamAngle(b.Step + k, sweep);
            var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
            TraceHit h = Trace(b.Pos, d, 600, e => e is PlayerEnt { Dead: false, M.Dashing: false }, live ? 1 : 0);
            Emit(live ? FxKind.Beam : FxKind.Warn, b.Pos, h.Pos, 255);
            if (live && h.Ent != null) Hurt(h.Ent, 55 * Dt, DamageType.Energy, b, Vector2.Zero);
        }
    }
}
