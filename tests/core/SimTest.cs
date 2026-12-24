using System.Numerics;
using Bounty.Core;
using Bounty.Core.Sim;
using Bounty.Core.World;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Bounty.Tests;

[TestSuite]
public class SimTest
{
    sealed class Host : IRoomHost
    {
        public readonly List<(PlayerEnt Victim, Ent? Killer)> Deaths = new();
        public bool BossDead, Owner = true;
        public void PlayerDied(RoomSim room, PlayerEnt victim, Ent? killer) => Deaths.Add((victim, killer));
        public void BossDied(RoomSim room, BossEnt boss) => BossDead = true;
        public void InventoryChanged(PlayerEnt p) { }
        public void Notify(PlayerEnt p, string text) { }
        public bool IsWorldOwner(RoomSim room, PlayerEnt p) => Owner;
    }

    const int Floor = 30;

    sealed class Arena
    {
        public readonly Host Host = new();
        public readonly RoomSim Room;
        public readonly PlayerEnt P;

        public Arena(params WeaponType[] weapons)
        {
            var node = new RoomNode { Id = 0, X = 5, Y = 0, CW = 1, CH = 1, Ring = 0, Kind = RoomKind.Normal };
            var g = new TileGrid(64, 36);
            for (int y = 0; y < 36; y++)
            for (int x = 0; x < 64; x++)
                if (x == 0 || y == 0 || x == 63 || y >= Floor) g.SetMat(x, y, y > Floor || x == 0 || x == 63 || y == 0 ? Mat.Bedrock : Mat.Rock);
            Room = new RoomSim(node, new RoomLayout { Grid = g }, Host, 3);
            P = Player(100, weapons);
        }

        public PlayerEnt Player(float x, params WeaponType[] weapons)
        {
            var p = new PlayerEnt { Kind = EntKind.Player, Half = PlayerMove.Half, Hp = 100, MaxHp = 100 };
            foreach (WeaponType w in weapons) p.Weapons.Add(new Weapon(w));
            p.L = 0;
            p.R = weapons.Length > 1 ? 1 : -1;
            if (weapons.Length > 0 && p.Weapons[0].Info.Hands == 2) p.R = 0;
            p.M.Pos = p.Pos = new Vector2(x, Floor * 8 - 10);
            Room.Enter(p);
            return p;
        }

        public CreatureEnt Beast(Species s, float x, float up = 0, bool frozen = true)
        {
            CreatureEnt c = Room.SpawnCreature(s, new Vector2(x, Floor * 8 - up));
            Room.Flush();
            c.Pos.X = x;
            c.Hidden = false;
            if (frozen) c.Stun = 100;
            return c;
        }

        public void Step(int ticks, Btn b = Btn.None, float aim = 0)
        {
            for (int i = 0; i < ticks; i++)
            {
                var f = new InputFrame { Buttons = b, Aim = InputFrame.PackAngle(aim) };
                Btn prev = P.M.Prev;
                PlayerMove.Step(ref P.M, f, Room.Grid, Room.Gates, P.Abilities);
                P.Pos = P.M.Pos;
                P.Vel = P.M.Vel;
                P.Left = MathF.Cos(aim) < 0;
                if (!P.Dead) Room.UsePlayer(P, f, prev);
                Room.Tick();
            }
        }

        public void Pool(int x0, int x1, Fluid f)
        {
            for (int x = x0; x <= x1; x++)
            {
                Room.Grid.SetMat(x, Floor, Mat.Empty);
                Room.Grid.SetFluid(x, Floor, f, 8);
            }
        }

        public int Count(Func<Cell, bool> f) => Room.Grid.Cells.Count(f);
    }

    static float DamageBy(WeaponType w, Species s, int ticks, Btn b = Btn.FireL, float gap = 60)
    {
        var a = new Arena(w);
        CreatureEnt c = a.Beast(s, 100 + gap, 6);
        c.MaxHp = c.Hp = 10000;
        a.Step(ticks, b);
        return 10000 - c.Hp;
    }

    [TestCase]
    public void EveryWeaponHurtsSomething()
    {
        foreach (WeaponType w in Enum.GetValues<WeaponType>())
        {
            if (w is WeaponType.None or WeaponType.Count or WeaponType.Bombs) continue;
            float d = DamageBy(w, Species.Mosshorn, 120, gap: 26);
            AssertFloat(d).OverrideFailureMessage($"{w} dealt {d}").IsGreater(5);
        }
    }

    [TestCase]
    public void BothHandsFireIndependently()
    {
        var a = new Arena(WeaponType.Sidearm, WeaponType.Shotgun);
        a.Step(2, Btn.FireR);
        AssertInt(a.P.Weapons[0].Mag).IsEqual(12);
        AssertInt(a.P.Weapons[1].Mag).IsEqual(4);
        a.Step(2, Btn.FireL | Btn.FireR);
        AssertInt(a.P.Weapons[0].Mag).IsEqual(11);
    }

    [TestCase]
    public void TwoHandedWeaponsTakeBothHands()
    {
        var a = new Arena(WeaponType.Sidearm, WeaponType.Saber, WeaponType.Sniper);
        RoomSim.Equip(a.P, 2, true);
        AssertThat((a.P.L, a.P.R)).IsEqual((2, 2));
        RoomSim.Equip(a.P, 1, false);
        AssertObject(a.P.Right_!).IsEqual(a.P.Weapons[1]);
        AssertObject(a.P.Left_).IsNull();
    }

    [TestCase]
    public void SniperPiercesAndReloadsSlowly()
    {
        var a = new Arena(WeaponType.Sniper);
        CreatureEnt c1 = a.Beast(Species.Emberback, 180), c2 = a.Beast(Species.Emberback, 240);
        a.Step(1, Btn.FireL);
        AssertBool(c1.Hp < c1.MaxHp && c2.Hp < c2.MaxHp).IsTrue();
        a.Step(60, Btn.FireL);
        AssertInt(a.P.Weapons[0].Mag).IsEqual(0);
    }

    [TestCase]
    public void LaserBurnsHotterOverTime()
    {
        float early = DamageBy(WeaponType.Laser, Species.Mosshorn, 20), later = DamageBy(WeaponType.Laser, Species.Mosshorn, 60);
        AssertFloat(later).IsGreater(early * 4);
    }

    [TestCase]
    public void LaserMeltsIceAndBouncesOffCrystal()
    {
        var a = new Arena(WeaponType.Laser);
        for (int y = 26; y < Floor; y++) a.Room.Grid.SetMat(20, y, Mat.Ice);
        a.Step(70, Btn.FireL);
        AssertBool(a.Count(c => c.Fluid == Fluid.Water) > 0).IsTrue();

        var b = new Arena(WeaponType.Laser);
        for (int y = 26; y < Floor; y++) b.Room.Grid.SetMat(20, y, Mat.Crystal);
        b.Step(1, Btn.FireL);
        AssertInt(b.Room.Fx.Count(f => f.Kind == FxKind.Beam)).IsGreater(1);
    }

    [TestCase]
    public void LightningElectrifiesWater()
    {
        var a = new Arena(WeaponType.Lightning);
        a.Pool(18, 40, Fluid.Water);
        CreatureEnt c = a.Beast(Species.Emberback, 300);
        c.Hp = c.MaxHp = 1000;
        a.Step(30);
        float before = c.Hp;
        a.Step(2, Btn.FireL, 0.2f);
        AssertFloat(before - c.Hp).IsGreater(8);
    }

    [TestCase]
    public void NapalmBurnsMossAndWaterPutsItOut()
    {
        var a = new Arena(WeaponType.Napalm);
        for (int x = 20; x < 40; x++) a.Room.Grid.SetMat(x, Floor, Mat.Moss);
        a.Step(60, Btn.FireL);
        AssertInt(a.Count(c => c.Fire > 0)).IsGreater(3);
        a.Step(900);
        AssertInt(a.Count(c => c.Mat == Mat.Moss)).IsLess(20);

        var b = new Arena(WeaponType.Napalm);
        b.Pool(14, 50, Fluid.Water);
        b.Step(90, Btn.FireL);
        AssertInt(b.Count(c => c.Fire > 0)).IsEqual(0);
    }

    [TestCase]
    public void WaterTurnsLavaToObsidian()
    {
        var a = new Arena();
        a.Pool(20, 25, Fluid.Lava);
        for (int x = 20; x < 26; x++) a.Room.Grid.SetFluid(x, Floor - 3, Fluid.Water, 8);
        a.Step(120);
        AssertInt(a.Count(c => c.Mat == Mat.Obsidian)).IsGreater(2);
    }

    [TestCase]
    public void SettledWaterStopsSendingUpdates()
    {
        var a = new Arena();
        for (int x = 20; x < 30; x++) a.Room.Grid.SetFluid(x, 10, Fluid.Water, 8);
        a.Step(900);
        a.Room.Grid.ClearDirty();
        a.Step(120);
        AssertInt(a.Room.Grid.Dirty.Count).IsEqual(0);
    }

    [TestCase]
    public void WaterSettlesFlat()
    {
        var a = new Arena();
        for (int y = 5; y < 25; y++)
        for (int x = 2; x < 8; x++) a.Room.Grid.SetFluid(x, y, Fluid.Water, 8);
        a.Step(3000);
        var depth = Enumerable.Range(1, 62).Select(x => Enumerable.Range(0, Floor).Sum(y => (int)a.Room.Grid.At(x, y).Level)).ToList();
        AssertInt(depth.Max() - depth.Min()).IsLess(4);
    }

    static ShotEnt ThrowBomb(Arena a)
    {
        a.Step(3, Btn.FireL, -0.3f);
        a.Step(80, Btn.None, -0.3f);
        return a.Room.Ents.OfType<ShotEnt>().Single(s => s.Shot == ShotKind.Bomb);
    }

    [TestCase]
    public void BombsWaitThenDetonateOnHoldAndDigRock()
    {
        var a = new Arena(WeaponType.Bombs);
        ThrowBomb(a);
        int rock = a.Count(c => c.Mat == Mat.Rock);
        a.Step(30, Btn.FireL);
        AssertInt(a.Room.Ents.OfType<ShotEnt>().Count()).IsEqual(0);
        AssertInt(a.Count(c => c.Mat == Mat.Rock)).IsLess(rock);
    }

    [TestCase]
    public void BulletsAndLightningSetOffBombs()
    {
        var a = new Arena(WeaponType.Bombs, WeaponType.Sidearm);
        ShotEnt bomb = ThrowBomb(a);
        Vector2 d = bomb.Pos - a.P.Pos + new Vector2(0, 2);
        a.Step(60, Btn.FireR, MathF.Atan2(d.Y, d.X));
        AssertBool(bomb.Dead).IsTrue();

        var b = new Arena(WeaponType.Bombs, WeaponType.Lightning);
        bomb = ThrowBomb(b);
        d = bomb.Pos - b.P.Pos;
        b.Step(2, Btn.FireR, MathF.Atan2(d.Y, d.X));
        AssertBool(bomb.Dead).IsTrue();
    }

    [TestCase]
    public void SaberDeflectsShotsBackAtTheShooter()
    {
        var a = new Arena(WeaponType.Saber);
        CreatureEnt c = a.Beast(Species.Mosshorn, 200);
        ShotEnt s = a.Room.Shoot(c, ShotKind.Bolt, new Vector2(130, a.P.Pos.Y), new Vector2(-230, 0), 10, DamageType.Energy);
        a.Room.Flush();
        a.Step(2, Btn.FireL);
        AssertObject(s.Owner).IsEqual(a.P);
        a.Step(60);
        AssertFloat(c.Hp).IsLess(c.MaxHp);
    }

    [TestCase]
    public void SeekersPreferBurningTargets()
    {
        var a = new Arena(WeaponType.Missiles);
        CreatureEnt near = a.Beast(Species.Skitter, 170), hot = a.Beast(Species.Bulwark, 280);
        near.Hp = near.MaxHp = hot.Hp = hot.MaxHp = 1000;
        hot.Burn = 100;
        a.Step(2, Btn.FireL, -0.6f);
        a.Step(100);
        AssertFloat(1000 - hot.Hp).IsGreater(20);
        AssertFloat(near.Hp).IsEqual(1000);
    }

    [TestCase]
    public void NeutralAnimalsOnlyFightBack()
    {
        var a = new Arena(WeaponType.Sidearm);
        CreatureEnt m1 = a.Beast(Species.Mosshorn, 190, 0, false), m2 = a.Beast(Species.Mosshorn, 230, 0, false);
        a.Step(120);
        AssertFloat(a.P.Hp).IsEqual(100);
        AssertObject(m1.Target).IsNull();
        a.Room.Hurt(m1, 5, DamageType.Kinetic, a.P, Vector2.Zero);
        AssertObject(m2.Target).IsEqual(a.P);
        a.Step(400);
        AssertFloat(a.P.Hp).IsLess(100);
    }

    [TestCase]
    public void HostileAnimalsHuntOnSight()
    {
        foreach (Species s in new[] { Species.Skitter, Species.Burrower, Species.Rimewing, Species.Stalker, Species.Sentry })
        {
            var a = new Arena(WeaponType.Sidearm);
            a.Beast(s, 200, SpeciesInfo.Of(s).Flies ? 50 : 0, false);
            a.Step(720);
            AssertFloat(a.P.Hp).OverrideFailureMessage($"{s} never landed a hit").IsLess(100);
        }
    }

    [TestCase]
    public void WeaknessesAndStrengthsHold()
    {
        float Hit(Species s, DamageType t, float knock = 0, float wet = 0)
        {
            var a = new Arena();
            CreatureEnt c = a.Beast(s, 200);
            c.Stun = 0;
            c.Left = true;
            c.Wet = wet;
            c.Hp = c.MaxHp = 1000;
            return a.Room.Hurt(c, 100, t, null, new Vector2(knock, 0));
        }
        AssertFloat(Hit(Species.Bulwark, DamageType.Kinetic, 10)).IsLess(20);
        AssertFloat(Hit(Species.Bulwark, DamageType.Kinetic, -10)).IsGreater(80);
        AssertFloat(Hit(Species.VoltJelly, DamageType.Shock)).IsEqual(0);
        AssertFloat(Hit(Species.Rimewing, DamageType.Fire)).IsGreater(200);
        AssertFloat(Hit(Species.Sentry, DamageType.Shock, 0, 1)).IsGreater(300);
        AssertFloat(Hit(Species.Emberback, DamageType.Fire)).IsEqual(0);
    }

    [TestCase]
    public void BulwarkStunsItselfOnWalls()
    {
        var a = new Arena();
        CreatureEnt c = a.Beast(Species.Bulwark, 440, 0, false);
        c.Left = false;
        c.State = AiState.Attack;
        c.T = 1.6f;
        c.Target = a.P;
        c.Provoked = 10;
        a.P.M.Pos.X = 300;
        a.Step(40);
        AssertFloat(c.Stun).IsGreater(0);
    }

    [TestCase]
    public void KillingAPlayerPaysMoreThanADeathByNature()
    {
        int Loot(bool pvp)
        {
            var a = new Arena(WeaponType.Sidearm, WeaponType.Saber);
            PlayerEnt v = a.Player(300, WeaponType.Sidearm, WeaponType.Shotgun);
            v.Ingredients[0] = 3;
            a.Room.Hurt(v, 500, DamageType.Kinetic, pvp ? a.P : null, Vector2.Zero);
            AssertInt(a.Host.Deaths.Count).IsEqual(1);
            a.Room.Flush();
            AssertInt(v.Weapons.Count).IsEqual(1);
            return a.Room.Ents.OfType<PickupEnt>().Count();
        }
        AssertInt(Loot(true)).IsGreater(Loot(false) + 5);
    }

    [TestCase]
    public void AbilitiesOpenTheirGates()
    {
        foreach (Ability ab in new[] { Ability.PhaseDash, Ability.GravBoots, Ability.ThermalShell })
        {
            float Walk(int abilities, Btn extra)
            {
                var g = new TileGrid(64, 36);
                for (int x = 0; x < 64; x++) g.SetMat(x, Floor, Mat.Rock);
                var gates = new[] { new Gate(ab, 160, 0, 176, Floor * 8) };
                var m = new MoveState { Pos = new Vector2(100, Floor * 8 - 10) };
                for (int i = 0; i < 90; i++)
                    PlayerMove.Step(ref m, new InputFrame { Buttons = Btn.Right | (i % 20 < 10 ? extra : 0) }, g, gates, abilities);
                return m.Pos.X;
            }
            AssertFloat(Walk(0, Btn.Dash)).IsLess(161);
            AssertFloat(Walk(1 << (int)ab, Btn.Dash)).IsGreater(180);
        }
    }

    [TestCase]
    public void CraftingConsumesIngredients()
    {
        var a = new Arena(WeaponType.Sidearm);
        Recipe r = Recipe.All.First(x => x.Out == RecipeOut.UpgradeLeft);
        AssertBool(a.Room.Craft(a.P, r)).IsFalse();
        foreach (var (item, n) in r.Cost) a.P.Ingredients[(int)item] = n;
        AssertBool(a.Room.Craft(a.P, r)).IsTrue();
        AssertInt(a.P.Weapons[0].Level).IsEqual(2);
        AssertInt(a.P.Ingredients.Sum()).IsEqual(0);
    }

    [TestCase]
    public void BossNeedsItsOwnerAndItsBanksBroken()
    {
        var map = new WorldMap(1);
        var node = new RoomNode { Id = 0, X = 0, Y = 0, CW = 1, CH = 1, Ring = 3, Kind = RoomKind.Core, Theme = Theme.Base };
        node.Exits.Add(new Exit { Side = Side.Left, CellX = 0, CellY = 0, Neighbor = 0 });
        var host = new Host { Owner = false };
        var room = new RoomSim(node, RoomBuilder.Build(map, node), host, 1);
        var p = new PlayerEnt { Kind = EntKind.Player, Half = PlayerMove.Half, Hp = 1e6f, MaxHp = 1e6f };
        p.Weapons.Add(new Weapon(WeaponType.Sidearm));
        p.M.Pos = p.Pos = new Vector2(100, 200);
        room.Enter(p);
        BossEnt b = room.Boss!;
        for (int i = 0; i < 60; i++) room.Tick();
        AssertThat(b.Move).IsEqual(BossMove.Dormant);
        host.Owner = true;
        var seen = new HashSet<BossMove>();
        for (int i = 0; i < 1500; i++) { room.Tick(); seen.Add(b.Move); }
        AssertFloat(p.Hp).IsLess(p.MaxHp);
        AssertFloat(room.Hurt(b, 50, DamageType.Kinetic, p, Vector2.Zero)).IsEqual(0);
        foreach (Ent bank in room.Ents.Where(e => e.Kind == EntKind.Bank).ToArray()) room.Hurt(bank, 1000, DamageType.Blast, p, Vector2.Zero);
        for (int i = 0; i < 1800; i++) { room.Tick(); seen.Add(b.Move); }
        AssertInt(seen.Count).IsEqual(6);
        AssertFloat(room.Hurt(b, 5000, DamageType.Kinetic, p, Vector2.Zero)).IsGreater(0);
        AssertBool(host.BossDead).IsTrue();
    }
}
