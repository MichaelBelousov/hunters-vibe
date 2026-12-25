using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public struct TraceHit
{
    public Vector2 Pos, Normal;
    public Ent? Ent;
    public int X, Y;
    public bool Tile;
    public float Dist;
}

public sealed partial class RoomSim
{
    const int MaxTraceSteps = 512;

    static float? RayBox(Vector2 o, Vector2 d, Vector2 c, Vector2 h)
    {
        float t0 = 0, t1 = float.MaxValue;
        for (int i = 0; i < 2; i++)
        {
            float oi = i == 0 ? o.X : o.Y, di = i == 0 ? d.X : d.Y, ci = i == 0 ? c.X : c.Y, hi = i == 0 ? h.X : h.Y;
            if (MathF.Abs(di) < 1e-6f)
            {
                if (MathF.Abs(oi - ci) > hi) return null;
                continue;
            }
            float a = (ci - hi - oi) / di, b = (ci + hi - oi) / di;
            if (a > b) (a, b) = (b, a);
            t0 = MathF.Max(t0, a);
            t1 = MathF.Min(t1, b);
            if (t0 > t1) return null;
        }
        return t0;
    }

    static bool Shootable(Ent e, Ent? owner)
    {
        if (e.Dead || e == owner || e is CreatureEnt { Species: Species.Burrower, Hidden: true }) return false;
        if (owner is CreatureEnt a && e is CreatureEnt b && a.Species == b.Species) return false;
        if (owner is BossEnt) return e is PlayerEnt;
        return e.Kind is EntKind.Player or EntKind.Creature or EntKind.Flora or EntKind.Crate or EntKind.Boss or EntKind.Bank;
    }

    public TraceHit TraceTiles(TileGrid g, Vector2 from, Vector2 dir, float range)
    {
        int x = (int)MathF.Floor(from.X / T), y = (int)MathF.Floor(from.Y / T);
        int sx = dir.X > 0 ? 1 : -1, sy = dir.Y > 0 ? 1 : -1;
        float dx = MathF.Abs(dir.X) < 1e-6f ? float.MaxValue : T / MathF.Abs(dir.X);
        float dy = MathF.Abs(dir.Y) < 1e-6f ? float.MaxValue : T / MathF.Abs(dir.Y);
        float tx = dx == float.MaxValue ? dx : ((sx > 0 ? (x + 1) * T - from.X : from.X - x * T) / MathF.Abs(dir.X));
        float ty = dy == float.MaxValue ? dy : ((sy > 0 ? (y + 1) * T - from.Y : from.Y - y * T) / MathF.Abs(dir.Y));
        float t = 0;
        Vector2 n = -dir;
        for (int i = 0; i < MaxTraceSteps; i++)
        {
            if (g.Solid(x, y)) return new TraceHit { Pos = from + dir * t, Normal = n, X = x, Y = y, Tile = true, Dist = t };
            if (tx < ty)
            {
                t = tx;
                tx += dx;
                x += sx;
                n = new Vector2(-sx, 0);
            }
            else
            {
                t = ty;
                ty += dy;
                y += sy;
                n = new Vector2(0, -sy);
            }
            if (t >= range) break;
        }
        return new TraceHit { Pos = from + dir * range, Dist = range };
    }

    public TraceHit Trace(Vector2 from, Vector2 dir, float range, Func<Ent, bool> filter, float fat = 0)
    {
        TraceHit hit = TraceTiles(Grid, from, dir, range);
        foreach (Ent e in Ents)
        {
            if (!filter(e)) continue;
            float? t = RayBox(from, dir, e.Pos, e.Half + new Vector2(fat));
            if (t is not { } d || d > hit.Dist) continue;
            hit = new TraceHit { Pos = from + dir * d, Dist = d, Ent = e, Normal = -dir };
        }
        return hit;
    }

    public bool Sees(Vector2 a, Vector2 b)
    {
        Vector2 d = b - a;
        float len = d.Length();
        return len < 1 || TraceTiles(Grid, a, d / len, len).Dist >= len - 1;
    }

    public ShotEnt Shoot(Ent owner, ShotKind k, Vector2 at, Vector2 vel, float dmg, DamageType type, float life = 2, float gravity = 0)
    {
        float h = k switch { ShotKind.Bomb or ShotKind.Napalm or ShotKind.Grenade or ShotKind.Mine or ShotKind.Swap or ShotKind.Flame => 3, ShotKind.Missile or ShotKind.Seeker or ShotKind.Orb or ShotKind.Disc => 2.5f, _ => 1 };
        return Add(new ShotEnt
        {
            Kind = EntKind.Shot, Sub = (byte)k, Pos = at, Vel = vel, Half = new Vector2(h, h), Owner = owner, Damage = dmg, Type = type,
            Life = life, Gravity = gravity, Angle = MathF.Atan2(vel.Y, vel.X), Hp = 1,
        });
    }

    void Fly(ShotEnt s)
    {
        s.Life -= Dt;
        if (s.Fuse >= 0 && (s.Fuse -= Dt) <= 0 || MineTripped(s))
        {
            Detonate(s, false);
            return;
        }
        if (s.Stuck)
        {
            if (Grid.Solid((int)(s.Pos.X / T), (int)((s.Pos.Y + 5) / T)) || Body.Overlaps(Grid, s.Pos, s.Half + new Vector2(1.5f))) return;
            s.Stuck = false;
        }
        if (s.Life <= 0)
        {
            if (s.Shot is ShotKind.Missile or ShotKind.Seeker) Explode(s.Pos, 24, s.Damage, s.Owner ?? s);
            if (s.Shot == ShotKind.Napalm) SplashNapalm(s);
            if (s.Shot == ShotKind.Grenade) Detonate(s, false);
            if (s.Shot == ShotKind.WallSeed) RaiseWall(s, s.Pos, Vector2.Zero);
            if (s.Shot is not (ShotKind.Bomb or ShotKind.Mine)) s.Dead = true;
            else s.Life = 1;
            return;
        }
        if (s.Shot is ShotKind.Missile or ShotKind.Seeker) Home(s);

        Cell cell = Body.CellAt(Grid, s.Pos);
        bool wet = cell.Fluid == Fluid.Water;
        if (wet && s.Shot is ShotKind.Napalm or ShotKind.Flame && wet)
        {
            Emit(FxKind.Steam, s.Pos);
            s.Dead = true;
            return;
        }
        if (cell.Fluid == Fluid.Water && s.Shot == ShotKind.IceShard)
        {
            Grid.SetMat((int)(s.Pos.X / T), (int)(s.Pos.Y / T), Mat.Ice);
            s.Dead = true;
            return;
        }
        if (cell.Fluid == Fluid.Lava && Ordnance(s))
        {
            Detonate(s, false);
            return;
        }
        if (s.Shot == ShotKind.Grenade && (cell.Fire > 0 || Body.CellAt(Grid, s.Pos + new Vector2(0, 5)).Fire > 0))
        {
            Detonate(s, false, true);
            return;
        }
        s.Vel.Y += s.Gravity * Dt;
        if (wet) s.Vel *= s.Shot is ShotKind.Bullet or ShotKind.Pellet or ShotKind.Disc ? 0.93f : 0.98f;
        s.Angle = MathF.Atan2(s.Vel.Y, s.Vel.X);

        float dist = s.Vel.Length() * Dt;
        if (dist < 0.001f) return;
        Vector2 dir = Vector2.Normalize(s.Vel);
        TraceHit hit = Trace(s.Pos, dir, dist, e => Shootable(e, s.Owner) && !(s.Shot is ShotKind.Bomb or ShotKind.Mine || (s.Shot == ShotKind.Grenade && s.Alt)) || HitsOrdnance(s, e) || LightsGrenade(s, e), s.Half.X);
        if (hit.Ent == null && !hit.Tile)
        {
            s.Pos += dir * dist;
            if (s.Pos.X < 0 || s.Pos.Y < 0 || s.Pos.X > WidthPx || s.Pos.Y > HeightPx) s.Dead = true;
            return;
        }
        Impact(s, hit, dir);
    }

    static bool HitsOrdnance(ShotEnt s, Ent e) =>
        s.Shot is ShotKind.Bullet or ShotKind.Pellet or ShotKind.Bolt or ShotKind.Orb or ShotKind.Disc or ShotKind.Swap or ShotKind.Flame or ShotKind.Ember &&
        !e.Dead && e is ShotEnt o && (Ordnance(o) || (o.Shot is ShotKind.Missile or ShotKind.Seeker && o.Owner != s.Owner));

    static bool LightsGrenade(ShotEnt s, Ent e) => s.Shot == ShotKind.Napalm && e is ShotEnt { Dead: false, Shot: ShotKind.Grenade };

    void Impact(ShotEnt s, TraceHit hit, Vector2 dir)
    {
        s.Pos = hit.Pos;
        if (s.Shot == ShotKind.Swap && hit.Ent != null && s.Owner is PlayerEnt swapper)
        {
            s.Dead = true;
            if (hit.Ent is not ShotEnt) Hurt(hit.Ent, s.Damage, s.Type, swapper, Vector2.Zero);
            SwapPlaces(swapper, hit.Ent, s.Alt ? 1 : 0.35f);
            return;
        }
        if (hit.Ent is ShotEnt ordnance)
        {
            Detonate(ordnance, false, s.Type == DamageType.Fire);
            s.Dead = true;
            return;
        }
        switch (s.Shot)
        {
            case ShotKind.Missile or ShotKind.Seeker:
                s.Dead = true;
                Explode(s.Pos - dir * 2, 26, s.Damage, s.Owner ?? s);
                return;
            case ShotKind.Napalm:
                s.Pos -= dir * 2;
                SplashNapalm(s);
                return;
            case ShotKind.Grenade:
                BounceGrenade(s, hit, dir);
                return;
            case ShotKind.Disc when hit.Ent == null:
                BounceDisc(s, hit);
                return;
            case ShotKind.WallSeed:
                s.Dead = true;
                RaiseWall(s, s.Pos - dir * 3, hit.Ent == null ? hit.Normal : -dir);
                return;
            case ShotKind.Flame when hit.Ent == null:
                s.Dead = true;
                Cells.Melt(hit.X, hit.Y);
                Cells.Ignite(hit.X, hit.Y, 90);
                Cells.Ignite((int)((s.Pos.X - dir.X * 3) / T), (int)((s.Pos.Y - dir.Y * 3) / T), 50);
                return;
            case ShotKind.Bomb or ShotKind.Mine:
                s.Stuck = true;
                s.Vel = Vector2.Zero;
                s.Pos -= dir * 2;
                return;
            case ShotKind.Ember:
                Cells.Ignite((int)((s.Pos.X - dir.X * 3) / T), (int)((s.Pos.Y - dir.Y * 3) / T), 40);
                break;
        }
        s.Dead = true;
        if (hit.Ent != null)
        {
            if (hit.Ent is CreatureEnt { Species: Species.Bulwark } or not CreatureEnt) Emit(FxKind.Spark, s.Pos);
            else Emit(FxKind.Blood, s.Pos, dir);
            if (s.Bounces >= 3) Announce(Combo.Carom, hit.Ent.Pos);
            Hurt(hit.Ent, s.Damage, s.Type, s.Owner, dir * MathF.Min(60, s.Damage * 5));
            if (s.Type == DamageType.Fire) hit.Ent.Burn = MathF.Max(hit.Ent.Burn, 1.5f);
            return;
        }
        Emit(FxKind.Spark, s.Pos);
        ChipTile(hit.X, hit.Y, s.Damage, s.Type);
    }

    void ChipTile(int x, int y, float dmg, DamageType type)
    {
        Mat m = Grid.At(x, y).Mat;
        float k = m is Mat.Glass or Mat.Moss ? 1 : m is Mat.Dirt or Mat.Ice or Mat.Flesh ? 0.5f : 0.12f;
        if (Grid.Damage(x, y, dmg * k)) Emit(FxKind.Shatter, new Vector2((x + 0.5f) * T, (y + 0.5f) * T), default, (int)m);
        if (type == DamageType.Fire) Cells.Ignite(x, y, 90);
    }

    /// Seekers follow heat: burning targets look several times closer than cold ones, and open fire can decoy them.
    void Home(ShotEnt s)
    {
        if (s.Target is not { Dead: false } || _tick % 12 == 0)
        {
            float best = 230;
            s.Target = null;
            foreach (Ent e in Ents)
            {
                if (e == s.Owner || e.Dead || e.Kind is not (EntKind.Player or EntKind.Creature or EntKind.Boss or EntKind.Bank)) continue;
                if (s.Shot == ShotKind.Seeker && e is not PlayerEnt) continue;
                if (e is CreatureEnt { Hidden: true } or BossEnt { Open: false }) continue;
                if (e is CreatureEnt { Info.Temper: Temper.Neutral, Provoked: <= 0, Burn: <= 0 }) continue;
                float d = Vector2.Distance(e.Pos, s.Pos) * (e.Burn > 0 ? 0.25f : 1);
                if (d >= best || !Sees(s.Pos, e.Pos)) continue;
                best = d;
                s.Target = e;
            }
        }
        float speed = s.Vel.Length();
        speed = MathF.Min(s.Shot == ShotKind.Seeker ? 130 : 260, speed + 260 * Dt);
        Vector2 dir = Vector2.Normalize(s.Vel);
        if (s.Target != null && s.Age > 0.12f)
        {
            Vector2 want = Vector2.Normalize(s.Target.Pos - s.Pos + new Vector2(0.01f, 0));
            dir = Vector2.Normalize(Vector2.Lerp(dir, want, s.Shot == ShotKind.Seeker ? 0.045f : 0.13f));
        }
        s.Vel = dir * speed;
    }

    void SplashNapalm(ShotEnt s)
    {
        s.Dead = true;
        Emit(FxKind.Fireball, s.Pos, new Vector2(22, 0));
        SpreadFire(s.Pos, s.Alt ? 40 : 30, 230);
        foreach (Ent e in Ents.ToArray())
            if (e is ShotEnt { Shot: ShotKind.Grenade } g && Vector2.Distance(g.Pos, s.Pos) < 30) Detonate(g, false, true);
        foreach (Ent e in Ents.ToArray())
            if (Shootable(e, s.Owner) && Vector2.Distance(e.Pos, s.Pos) < 30)
            {
                Hurt(e, s.Damage, DamageType.Fire, s.Owner, Vector2.Zero);
                if (e.Wet <= 0) e.Burn = 4;
            }
    }

    public void SpreadFire(Vector2 at, float radius, int ticks) => ForTiles(at, radius, (x, y) =>
    {
        if (Grid.Solid(x, y) ? Mats.Has(Grid.At(x, y).Mat, MatFlags.Flammable) : Grid.Solid(x, y + 1) || Grid.At(x, y + 1).Mat == Mat.Platform)
            Cells.Ignite(x, y, ticks);
        else if (Grid.At(x, y).Mat == Mat.Ice) Cells.Melt(x, y);
    });

    public void Detonate(ShotEnt s, bool overcharged, bool fiery = false)
    {
        if (s.Dead) return;
        s.Dead = true;
        if (overcharged || fiery) Announce(overcharged ? Combo.Overcharge : Combo.CookOff, s.Pos);
        Explode(s.Pos, (Ordnance(s) ? 48 : 24) * (overcharged ? 1.4f : 1), s.Damage * (overcharged ? 1.3f : 1), s.Owner ?? s, fiery);
        if (overcharged) Arcs(s.Pos, 90, 14, s.Owner, 4, null);
    }

    /// Fire inside the blast turns it into a larger fireball that scatters flames.
    public void Explode(Vector2 at, float radius, float dmg, Ent source, bool fiery = false)
    {
        bool fire = fiery;
        ForTiles(at, radius * 0.8f, (x, y) => fire |= Grid.At(x, y).Fire > 0);
        if (fire) radius *= 1.3f;
        Emit(fire ? FxKind.Fireball : FxKind.Explosion, at, new Vector2(radius, 0));
        ForTiles(at, radius * 0.85f, (x, y) =>
        {
            float fall = 1 - Vector2.Distance(at, new Vector2((x + 0.5f) * T, (y + 0.5f) * T)) / (radius * 1.2f);
            if (Grid.Solid(x, y))
            {
                Mat m = Grid.At(x, y).Mat;
                if (dmg > 0 && Grid.Damage(x, y, dmg * 1.3f * fall) && Rng.Chance(0.4f))
                    Emit(FxKind.Shatter, new Vector2((x + 0.5f) * T, (y + 0.5f) * T), default, (int)m);
            }
        });
        if (fire) SpreadFire(at, radius, 150);
        foreach (Ent e in Ents.ToArray())
        {
            if (e.Dead) continue;
            float d = MathF.Max(0, Vector2.Distance(e.Pos, at) - e.Half.X);
            if (d > radius) continue;
            float fall = 1 - 0.65f * d / radius;
            if (e is ShotEnt o)
            {
                if (Ordnance(o) || o.Shot == ShotKind.Missile) Detonate(o, false);
                continue;
            }
            Vector2 away = e.Pos - at + new Vector2(0, -6);
            Vector2 knock = away.LengthSquared() < 0.01f ? new Vector2(0, -1) : Vector2.Normalize(away);
            if (e is PickupEnt { Floating: false } p) p.Vel += knock * 120 * fall;
            float self = e == source ? 0.35f : 1;
            Hurt(e, dmg * fall * self, DamageType.Blast, source, knock * 260 * fall);
            if (fire && e.Wet <= 0 && e.Kind is EntKind.Player or EntKind.Creature) e.Burn = MathF.Max(e.Burn, 2.5f);
        }
    }

    /// Chain lightning. Every struck point also energises whatever water or metal it touches.
    public void Arcs(Vector2 from, float range, float dmg, Ent? owner, int jumps, Ent? first)
    {
        var struck = new HashSet<Ent>();
        Ent? next = first;
        Vector2 at = from;
        for (int j = 0; j < jumps; j++)
        {
            if (next == null)
            {
                float best = range;
                foreach (Ent e in Ents)
                {
                    bool ordnance = Ordnance(e) && !e.Dead;
                    if (struck.Contains(e) || (!ordnance && !Shootable(e, owner))) continue;
                    float d = Vector2.Distance(e.Pos, at) * (e.Wet > 0 ? 0.6f : 1);
                    if (d >= best || !Sees(at, e.Pos)) continue;
                    best = d;
                    next = e;
                }
            }
            if (next == null) return;
            struck.Add(next);
            Emit(FxKind.Arc, at, next.Pos, 0);
            at = next.Pos;
            if (next is ShotEnt bomb)
            {
                Detonate(bomb, true);
                return;
            }
            Hurt(next, dmg, DamageType.Shock, owner, Vector2.Zero);
            if (next is CreatureEnt { Species: Species.Sentry }) next.Stun = MathF.Max(next.Stun, 0.7f);
            dmg *= 0.75f;
            next = null;
        }
    }

    public void Electrify(Vector2 at, float dmg, Ent? owner)
    {
        var cells = new HashSet<int>();
        int cx = (int)(at.X / T), cy = (int)(at.Y / T);
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
            if (cells.Count == 0) Cells.Conduct(cx + dx, cy + dy, 700, 7, cells);
        if (cells.Count == 0) return;
        foreach (int i in cells)
        {
            if (Grid.Cells[i].Mat != Mat.Energy) continue;
            Announce(Combo.LiveWall, new Vector2(i % Grid.W * T, i / Grid.W * T));
            dmg *= 2;
            break;
        }
        int k = 0;
        foreach (int i in cells)
            if (k++ % 9 == 0)
            {
                var p = new Vector2((i % Grid.W + 0.5f) * T, (i / Grid.W + 0.5f) * T);
                Emit(FxKind.Arc, p, p + Rng.Dir() * 14, 1);
            }
        foreach (Ent e in Ents.ToArray())
        {
            if (e.Dead || e.Kind is not (EntKind.Player or EntKind.Creature)) continue;
            bool touches = false;
            for (float y = e.Pos.Y - e.Half.Y; y <= e.Pos.Y + e.Half.Y + 5 && !touches; y += 4)
                touches = cells.Contains(Grid.Idx(Math.Clamp((int)(e.Pos.X / T), 0, Grid.W - 1), Math.Clamp((int)(y / T), 0, Grid.H - 1)));
            foreach (int i in cells)
                touches |= Grid.Cells[i].Mat == Mat.Energy && e.Overlaps(new Vector2((i % Grid.W + 0.5f) * T, (i / Grid.W + 0.5f) * T), new Vector2(T));
            if (touches) Hurt(e, e == owner ? dmg * 0.5f : dmg, DamageType.Shock, owner, Vector2.Zero);
        }
    }

    public void UsePlayer(PlayerEnt p, in InputFrame input, Btn prev)
    {
        p.Scoped = false;
        p.FireAnim = MathF.Max(0, p.FireAnim - Dt);
        Btn pressed = input.Buttons & ~prev;
        if ((pressed & Btn.SwapL) != 0) Cycle(p, 0);
        if ((pressed & Btn.SwapR) != 0) Cycle(p, 1);
        if ((pressed & Btn.Heal) != 0) UseItem(p, p.Bag.Items.Find(i => i.Kind == PickupKind.Medkit));
        if ((pressed & Btn.Detonate) != 0) DetonateAll(p);

        foreach (Weapon w in p.Weapons) TickWeapon(p, w);
        if (p.Stun > 0) return;
        bool l = (input.Buttons & Btn.FireL) != 0, r = (input.Buttons & Btn.FireR) != 0;
        if (p.Left_ is { Info.Hands: 2 } two)
        {
            Use(p, two, l || r, r && !l, input.AimDir, 0);
            return;
        }
        if (p.Left_ is { } lw) Use(p, lw, l, false, input.AimDir, -1);
        if (p.Right_ is { } rw && rw != p.Left_) Use(p, rw, r, false, input.AimDir, 1);
    }

    void TickWeapon(PlayerEnt p, Weapon w)
    {
        w.Cooldown -= Dt;
        if (w.Reload > 0)
        {
            w.Reload -= Dt;
            if (w.Reload <= 0) w.Mag = w.Info.Mag;
        }
        w.Heat = MathF.Max(0, w.Heat - Dt * 0.4f);
        if (w.Heat <= 0) w.Overheated = false;
        w.Spin = MathF.Max(0, w.Spin - Dt * 0.8f);
    }

    void Cycle(PlayerEnt p, int hand)
    {
        if (!p.Bag.Cycle(hand)) return;
        p.Refresh();
        _host.InventoryChanged(p);
    }

    public void DetonateAll(PlayerEnt p)
    {
        foreach (Ent e in Ents.ToArray())
            if (e is ShotEnt { Shot: ShotKind.Bomb or ShotKind.Mine } s && s.Owner == p) Detonate(s, false);
    }

    static float Power(PlayerEnt p, Weapon w)
    {
        float k = 1 + 0.25f * (w.Level - 1);
        if (w.Info.Type is DamageType.Shock or DamageType.Energy) k *= 1 + 0.2f * p.Modules[(int)Module.Capacitor];
        if (w.Kind is WeaponType.Saber or WeaponType.Halberd or WeaponType.Nunchuks) k *= 1 + 0.2f * p.Modules[(int)Module.Servo];
        return k * w.Info.Damage;
    }

    void Use(PlayerEnt p, Weapon w, bool held, bool alt, Vector2 aim, int hand)
    {
        bool click = held && !w.Held, release = !held && w.Held;
        w.Held = held;
        if (w.Kind == WeaponType.Sniper && w.Big && alt)
        {
            p.Scoped = true;
            return;
        }
        if (w.Kind == WeaponType.Bombs)
        {
            UseBombs(p, w, held, release, aim);
            return;
        }
        if (!held)
        {
            w.Focus = 0;
            return;
        }
        p.FireAnim = 0.1f;
        Vector2 muzzle = p.Pos + new Vector2(hand * 2, -2) + aim * 11;
        if (Body.Overlaps(Grid, muzzle, new Vector2(1, 1))) muzzle = p.Pos + new Vector2(0, -2);
        if (WeaponInfo.Heats(w.Type))
        {
            if (w.Kind == WeaponType.Laser) UseLaser(p, w, muzzle, aim);
            else UseFreeze(p, w, muzzle, aim);
            return;
        }
        if (w.Cooldown > 0 || w.Reload > 0) return;
        if (w.Info.Mag > 0 && w.Mag <= 0) return;

        float dmg = Power(p, w), rate = MathF.Pow(0.9f, p.Modules[(int)Module.Overclock]);
        w.Cooldown = w.Info.Cooldown * rate;
        float angle = MathF.Atan2(aim.Y, aim.X);
        Vector2 Spread(float s)
        {
            float a = angle + Rng.Range(-s, s);
            return new Vector2(MathF.Cos(a), MathF.Sin(a));
        }

        switch (w.Kind)
        {
            case WeaponType.Sidearm:
                Shoot(p, ShotKind.Bullet, muzzle, Spread(0.02f) * 430, dmg, DamageType.Kinetic, 1.2f);
                Emit(FxKind.Muzzle, muzzle, aim);
                break;
            case WeaponType.MachineGun:
                Shoot(p, ShotKind.Bullet, muzzle, Spread(0.09f) * 470, dmg, DamageType.Kinetic, 1.1f);
                Emit(FxKind.Muzzle, muzzle, aim);
                break;
            case WeaponType.Shotgun:
                for (int i = 0; i < (w.Big ? 7 : 5); i++) Shoot(p, ShotKind.Pellet, muzzle, Spread(w.Big ? 0.24f : 0.34f) * Rng.Range(330f, 420f), dmg, DamageType.Kinetic, 0.42f);
                p.M.Vel -= aim * (w.Big ? 150 : 90);
                Emit(FxKind.Muzzle, muzzle, aim, 1);
                break;
            case WeaponType.Sniper: FireSniper(p, muzzle, aim, dmg); break;
            case WeaponType.Lightning:
                Ent? first = null;
                float best = w.Big ? 170 : 120;
                foreach (Ent e in Ents)
                {
                    if (!Shootable(e, p) && !Ordnance(e)) continue;
                    Vector2 d = e.Pos - muzzle;
                    float len = d.Length();
                    if (len >= best || len < 1 || Vector2.Dot(d / len, aim) < 0.88f || !Sees(muzzle, e.Pos)) continue;
                    best = len;
                    first = e;
                }
                if (first != null)
                {
                    Arcs(muzzle, 95, dmg, p, w.Big ? 4 : 2, first);
                    Electrify(first.Pos + new Vector2(0, first.Half.Y), dmg * 0.7f, p);
                }
                else
                {
                    TraceHit h = TraceTiles(Grid, muzzle, aim, w.Big ? 150 : 110);
                    for (float d = 0; d < h.Dist; d += T)
                        if (Body.CellAt(Grid, muzzle + aim * d).Fluid == Fluid.Water) { h.Pos = muzzle + aim * d; break; }
                    Emit(FxKind.Arc, muzzle, h.Pos, 0);
                    Electrify(h.Pos, dmg, p);
                }
                break;
            case WeaponType.Saber: Slash(p, aim, 34, 1.15f, dmg, DamageType.Blade, 90, 0); break;
            case WeaponType.Halberd:
                if (alt)
                {
                    p.M.Vel += aim * 260;
                    w.Cooldown *= 1.35f;
                    Slash(p, aim, 60, 0.35f, dmg * 1.3f, DamageType.Blade, 190, 1);
                }
                else Slash(p, aim, 50, 1.7f, dmg, DamageType.Blade, 170, 0);
                break;
            case WeaponType.Nunchuks:
                w.Spin = MathF.Min(1, w.Spin + 0.16f);
                w.Cooldown = w.Info.Cooldown * rate * (1.9f - w.Spin);
                Slash(p, aim, 30, 2.1f, dmg, DamageType.Shock, 40, 2);
                Electrify(p.Pos + aim * 22, dmg * 0.6f, p);
                break;
            case WeaponType.Missiles:
                Shoot(p, ShotKind.Missile, muzzle, (aim + new Vector2(0, -0.25f)) * 130, dmg, DamageType.Blast, 2.6f);
                Emit(FxKind.Muzzle, muzzle, aim, 1);
                break;
            case WeaponType.FlameThrower:
                Shoot(p, ShotKind.Flame, muzzle, Spread(0.14f) * Rng.Range(190f, 240f) + p.M.Vel * 0.4f, dmg, DamageType.Fire, Rng.Range(0.36f, 0.5f) * (w.Big ? 1 : 0.7f), -60);
                break;
            case WeaponType.Grenades:
                Shoot(p, ShotKind.Grenade, muzzle, aim * 300 + new Vector2(0, -40), dmg, DamageType.Blast, 6, 620);
                Emit(FxKind.Muzzle, muzzle, aim, 1);
                break;
            case WeaponType.Swapper:
                Shoot(p, ShotKind.Swap, muzzle, aim * (w.Big ? 560 : 380), dmg, DamageType.Energy, 0.9f).Alt = w.Big;
                break;
            case WeaponType.Ricochet:
                for (int i = w.Big ? -1 : 0; i <= (w.Big ? 1 : 0); i++)
                    Shoot(p, ShotKind.Disc, muzzle, Vector2.Transform(aim, Matrix3x2.CreateRotation(i * 0.14f)) * 330, dmg, DamageType.Kinetic, 4);
                break;
            case WeaponType.WallGun:
                Shoot(p, ShotKind.WallSeed, muzzle, aim * 420, 0, DamageType.Energy, 0.4f).Alt = w.Big;
                break;
            case WeaponType.Mines:
                for (int i = w.Big ? -1 : 0; i <= (w.Big ? 1 : 0); i++) LayMine(p, muzzle, aim * (200 + i * 70) + p.M.Vel * 0.4f, dmg, w.Big ? MaxMines * 2 : MaxMines);
                break;
            case WeaponType.Napalm:
                var n = Shoot(p, ShotKind.Napalm, muzzle, aim * 270, dmg, DamageType.Fire, alt ? 0.4f : 3, 420);
                n.Alt = alt;
                Emit(FxKind.Muzzle, muzzle, aim, 1);
                break;
        }
        Spend(p, w);
        Wear(p, w, 1);
    }

    /// Large weapons wear out with use and are lost at zero. The owner hears about it well before.
    void Wear(PlayerEnt p, Weapon w, float use)
    {
        if (w.Info.Life <= 0) return;
        float was = w.Condition;
        w.Condition -= use / w.Info.Life;
        if ((int)(was * 50) != (int)(w.Condition * 50)) _host.InventoryChanged(p);
        if (was > 0.25f && w.Condition <= 0.25f) _host.Notify(p, $"{w.Info.Name} IS NEARLY BROKEN. REPAIR IT");
        if (w.Condition > 0) return;
        p.Bag.Items.RemoveAll(i => i.Weapon == w);
        if (p.Bag.Items.Find(i => i.Is(PickupKind.Weapon, (int)WeaponType.Sidearm)) is { Zone: Zone.Pack } spare) p.Bag.Toggle(spare);
        p.Refresh();
        _host.InventoryChanged(p);
        _host.Notify(p, $"YOUR {w.Info.Name} BROKE");
        Emit(FxKind.Shatter, p.Pos);
    }

    static void Spend(PlayerEnt p, Weapon w)
    {
        if (w.Info.Mag == 0) return;
        if (--w.Mag <= 0) w.Reload = w.Info.Reload * MathF.Pow(0.85f, p.Modules[(int)Module.Loader]);
    }

    void UseBombs(PlayerEnt p, Weapon w, bool held, bool release, Vector2 aim)
    {
        w.Hold = held ? w.Hold + Dt : release ? w.Hold : 0;
        if (held && w.Hold >= 0.35f && w.Hold - Dt < 0.35f) DetonateAll(p);
        if (!release) return;
        bool tap = w.Hold < 0.35f;
        w.Hold = 0;
        if (!tap || w.Cooldown > 0 || w.Mag <= 0) return;
        w.Cooldown = w.Info.Cooldown;
        Shoot(p, ShotKind.Bomb, p.Pos + new Vector2(0, -4), aim * (w.Big ? 340 : 230) + p.M.Vel * 0.4f, Power(p, w), DamageType.Blast, 60, 620);
        Spend(p, w);
    }

    void FireSniper(PlayerEnt p, Vector2 from, Vector2 aim, float dmg)
    {
        Vector2 at = from;
        var pierced = new HashSet<Ent>();
        float left = 900;
        for (int i = 0; i < 12 && left > 0; i++)
        {
            TraceHit h = Trace(at, aim, left, e => !pierced.Contains(e) && (Shootable(e, p) || Ordnance(e)));
            left -= h.Dist;
            at = h.Pos;
            if (h.Ent is ShotEnt b) Detonate(b, false);
            else if (h.Ent != null)
            {
                Hurt(h.Ent, dmg, DamageType.Kinetic, p, aim * 160);
                Emit(FxKind.Blood, at, aim);
            }
            else if (h.Tile)
            {
                if (!Grid.Damage(h.X, h.Y, 40)) break;
                Emit(FxKind.Shatter, at);
            }
            else break;
            if (h.Ent != null) pierced.Add(h.Ent);
            dmg *= 0.85f;
        }
        Emit(FxKind.Tracer, from, at);
        Emit(FxKind.Muzzle, from, aim, 1);
        Emit(FxKind.Spark, at);
        p.M.Vel -= aim * 90;
    }

    void UseLaser(PlayerEnt p, Weapon w, Vector2 from, Vector2 aim)
    {
        if (!HeatUp(w, from)) return;
        Wear(p, w, Dt);
        float dps = Power(p, w) * (1 + 3 * MathF.Min(1, w.Focus));
        Ent? hit = Beam(from, aim, 420, dps, p, w.Focus);
        w.Focus = hit != null && hit.Id == w.FocusId ? w.Focus + Dt / 1.6f : 0;
        w.FocusId = hit?.Id ?? 0;
    }

    /// Follows a beam through water, off crystal and off stalkers, burning whatever it finally lands on.
    Ent? Beam(Vector2 from, Vector2 dir, float range, float dps, Ent owner, float focus)
    {
        Ent? result = null;
        for (int bounce = 0; bounce < 5 && range > 0; bounce++)
        {
            Ent? skip = bounce == 0 ? owner : null;
            TraceHit h = Trace(from, dir, range, e => Shootable(e, skip) || Ordnance(e) || e is ShotEnt { Shot: ShotKind.Missile });
            for (float d = 0; d < h.Dist; d += T)
            {
                Vector2 q = from + dir * d;
                if (Body.CellAt(Grid, q).Fluid != Fluid.Water) continue;
                if (Rng.Chance(0.15f)) Emit(FxKind.Steam, q);
                if (Rng.Chance(0.06f)) Grid.SetFluid((int)(q.X / T), (int)(q.Y / T), Fluid.Water, Body.CellAt(Grid, q).Level - 1);
                dps *= 0.93f;
            }
            Emit(FxKind.Beam, from, h.Pos, (int)(focus * 200));
            range -= h.Dist;
            if (h.Ent is ShotEnt s)
            {
                if (Heat(-1 - s.Id, dps) > 12) Detonate(s, false, true);
                return null;
            }
            if (h.Ent is CreatureEnt { Species: Species.Stalker } st)
            {
                st.Reveal = 1;
                Provoke(st, owner);
                Vector2 n = Vector2.Normalize(h.Pos - st.Pos + new Vector2(0.01f, -2));
                dir = Vector2.Normalize(Vector2.Reflect(dir, n));
                from = st.Pos + dir * (st.Half.X + 6);
                continue;
            }
            if (h.Ent != null)
            {
                Hurt(h.Ent, dps * Dt, DamageType.Energy, owner, Vector2.Zero);
                if (focus > 0.5f && h.Ent.Wet <= 0) h.Ent.Burn = MathF.Max(h.Ent.Burn, 1);
                return h.Ent;
            }
            if (!h.Tile) return result;
            Mat m = Grid.At(h.X, h.Y).Mat;
            if (Mats.Has(m, MatFlags.Reflective))
            {
                dir = Vector2.Reflect(dir, h.Normal);
                from = h.Pos + h.Normal * 0.5f;
                Emit(FxKind.Spark, from);
                continue;
            }
            float heat = Heat(Grid.Idx(h.X, h.Y), dps);
            if (m == Mat.Ice && heat > 5) Cells.Melt(h.X, h.Y);
            else if (m == Mat.Moss && heat > 3) Cells.Ignite(h.X, h.Y, 90);
            else if (m is Mat.Dirt or Mat.Glass or Mat.Rock or Mat.Flesh) Grid.Damage(h.X, h.Y, dps * Dt);
            return result;
        }
        return result;
    }

    float Heat(int key, float dps)
    {
        _heat.TryGetValue(key, out float v);
        return _heat[key] = v + dps * Dt;
    }

    /// Melee arc. Swinging also bats projectiles back at whoever fired them.
    void Slash(PlayerEnt p, Vector2 aim, float reach, float arc, float dmg, DamageType type, float knock, int style)
    {
        Emit(FxKind.Slash, p.Pos + new Vector2(0, -2), aim * reach, style);
        float cos = MathF.Cos(arc);
        foreach (Ent e in Ents.ToArray())
        {
            Vector2 d = e.Pos - p.Pos;
            float len = MathF.Max(0.1f, d.Length());
            if (len - e.Half.X > reach || (len > 14 && Vector2.Dot(d / len, aim) < cos)) continue;
            if (e is ShotEnt s && s.Owner != p && !s.Dead)
            {
                s.Vel = aim * MathF.Max(s.Vel.Length(), 240) * 1.1f;
                s.Owner = p;
                s.Target = null;
                s.Damage *= 1.5f;
                s.Stuck = false;
                Emit(FxKind.Deflect, s.Pos);
                continue;
            }
            if (e is ShotEnt own && Ordnance(own) && own.Owner == p && own.Age > 0.25f)
            {
                own.Stuck = false;
                own.Vel = aim * 320;
                own.Pos += new Vector2(0, -2);
                continue;
            }
            if (!Shootable(e, p) || !Sees(p.Pos, e.Pos)) continue;
            Hurt(e, dmg, type, p, aim * knock);
            Emit(FxKind.Blood, e.Pos, aim);
            if (type == DamageType.Shock && e is CreatureEnt c) c.Stun = MathF.Max(c.Stun, 0.18f);
        }
        for (float r = 8; r <= reach; r += 8)
        {
            Vector2 q = p.Pos + aim * r;
            int x = (int)(q.X / T), y = (int)(q.Y / T);
            if (!Grid.Solid(x, y)) continue;
            ChipTile(x, y, dmg, type);
            break;
        }
    }
}
