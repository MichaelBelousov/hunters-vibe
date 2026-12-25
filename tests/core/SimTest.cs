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
            foreach (WeaponType w in weapons) p.Give(PickupKind.Weapon, (int)w);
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
            if (w is WeaponType.None or WeaponType.Count || WeaponInfo.Kind(w) is WeaponType.Bombs or WeaponType.WallGun) continue;
            float d = DamageBy(w, Species.Mosshorn, 120, gap: 26);
            AssertFloat(d).OverrideFailureMessage($"{w} dealt {d}").IsGreater(5);
        }
    }

    [TestCase]
    public void BothHandsFireIndependently()
    {
        var a = new Arena(WeaponType.Sidearm, WeaponType.Bombs);
        a.Step(2, Btn.FireR);
        a.Step(1);
        AssertInt(a.P.Weapons[0].Mag).IsEqual(12);
        AssertInt(a.P.Weapons[1].Mag).IsEqual(3);
        a.Step(2, Btn.FireL | Btn.FireR);
        AssertInt(a.P.Weapons[0].Mag).IsEqual(11);
    }

    [TestCase]
    public void TwoHandedWeaponsTakeBothHands()
    {
        var a = new Arena(WeaponType.Sidearm, WeaponType.Saber, WeaponType.Sniper);
        Inventory bag = a.P.Bag;
        Item saber = bag.Items[1], sniper = bag.Items[2];
        AssertThat(sniper.Zone).IsEqual(Zone.Pack);
        AssertBool(bag.Move(sniper, Zone.Hands, 1, 0, 0)).IsFalse();
        AssertBool(bag.Move(sniper, Zone.Hands, 0, 0, 0)).IsTrue();
        AssertObject(a.P.Left_!).IsEqual(a.P.Right_!);
        AssertThat(saber.Zone).IsEqual(Zone.Pack);
        AssertBool(bag.Move(saber, Zone.Hands, 1, 0, 0)).IsTrue();
        AssertObject(a.P.Right_!).IsEqual(saber.Weapon!);
        AssertObject(a.P.Left_).IsNull();
    }

    [TestCase]
    public void OnlySmallWeaponsAreOneHanded()
    {
        var small = Enum.GetValues<WeaponType>().Where(w => w is not (WeaponType.None or WeaponType.Count) && WeaponInfo.Of(w).Hands == 1).ToArray();
        AssertThat(small).IsEqual(new[] { WeaponType.Sidearm, WeaponType.Saber, WeaponType.Nunchuks, WeaponType.Bombs,
            WeaponType.Swapper, WeaponType.Ricochet, WeaponType.WallGun, WeaponType.Mines, WeaponType.Smg, WeaponType.SawnOff, WeaponType.HandCannon, WeaponType.LaserPistol,
            WeaponType.ShockPistol, WeaponType.MicroSeekers, WeaponType.NapalmPistol, WeaponType.FrostPistol, WeaponType.Torch, WeaponType.GrenadePistol });
    }

    [TestCase]
    public void EveryGunHasASmallAndAStrongerLargeVersion()
    {
        foreach (WeaponType t in Enum.GetValues<WeaponType>())
        {
            if (t is WeaponType.None or WeaponType.Count or WeaponType.Sidearm or WeaponType.Saber or WeaponType.Halberd or WeaponType.Nunchuks) continue;
            WeaponType twin = WeaponInfo.Twin(t);
            AssertThat(twin).OverrideFailureMessage($"{t} has no twin").IsNotEqual(WeaponType.None);
            AssertThat(WeaponInfo.Twin(twin)).IsEqual(t);
            WeaponInfo a = WeaponInfo.Of(t), b = WeaponInfo.Of(twin);
            AssertInt(a.Hands + b.Hands).IsEqual(3);
            var (small, big) = a.Hands == 1 ? (a, b) : (b, a);
            AssertFloat(big.Damage).IsGreaterEqual(small.Damage);
            if (small.Mag == 0 || big.Mag == 1) continue;
            AssertInt(big.Mag).OverrideFailureMessage(big.Name).IsGreater(small.Mag);
            AssertFloat(big.Reload).OverrideFailureMessage(big.Name).IsLess(small.Reload);
        }
    }

    [TestCase]
    public void LayoutsRememberWhatEachHandHolds()
    {
        var a = new Arena(WeaponType.Smg, WeaponType.Swapper, WeaponType.Shotgun);
        Inventory bag = a.P.Bag;
        Item smg = bag.Items[0], swap = bag.Items[1], shotgun = bag.Items[2];
        a.Room.ScrollLayout(a.P, 1);
        AssertInt(bag.Layout).IsEqual(0);

        AssertBool(bag.Select(1)).IsTrue();
        AssertObject(bag.Hand(0)).IsNull();
        AssertBool(bag.Move(shotgun, Zone.Hands, 0, 0, 0)).IsTrue();
        a.Room.ScrollLayout(a.P, 1);
        AssertInt(bag.Layout).IsEqual(0);
        AssertObject(a.P.Left_!).IsEqual(smg.Weapon!);
        AssertObject(a.P.Right_!).IsEqual(swap.Weapon!);
        a.Room.ScrollLayout(a.P, -1);
        AssertInt(bag.Layout).IsEqual(1);
        AssertObject(a.P.Right_!).IsEqual(shotgun.Weapon!);

        a.Room.PutDown(a.P, swap);
        a.Room.ScrollLayout(a.P, 1);
        AssertObject(a.P.Left_!).IsEqual(smg.Weapon!);
        AssertObject(a.P.Right_).IsNull();
        a.Room.PutDown(a.P, shotgun);
        AssertBool(bag.IsEmpty(1)).IsTrue();
    }

    [TestCase]
    public void AFullPackRefusesALayoutWithoutLosingAnything()
    {
        var a = new Arena(WeaponType.Shotgun);
        Inventory bag = a.P.Bag;
        for (int i = 0; i < 56; i++) a.P.Give(PickupKind.Medkit, 0, 3);
        int items = bag.Items.Count;
        AssertBool(bag.Select(2)).IsFalse();
        AssertInt(bag.Items.Count).IsEqual(items);
        AssertInt(bag.Layout).IsEqual(0);
        AssertThat(a.P.Left_!.Type).IsEqual(WeaponType.Shotgun);
    }

    [TestCase]
    public void LargeGadgetsDoMore()
    {
        var a = new Arena(WeaponType.DiscCannon);
        a.Step(1, Btn.FireL);
        AssertInt(a.Room.Ents.OfType<ShotEnt>().Count()).IsEqual(3);
        var b = new Arena(WeaponType.MineLauncher);
        b.Step(1, Btn.FireR, -0.4f);
        AssertInt(b.Room.Ents.OfType<ShotEnt>().Count()).IsEqual(3);
        int Wall(WeaponType w)
        {
            var c = new Arena(w);
            c.Step(1, Btn.FireL);
            c.Step(60);
            return c.Count(x => x.Mat == Mat.Energy);
        }
        AssertInt(Wall(WeaponType.Rampart)).IsGreater(Wall(WeaponType.WallGun));
    }

    [TestCase]
    public void AFoundLongGunIsOneKeyAway()
    {
        var a = new Arena(WeaponType.Sidearm);
        a.Room.Take(a.P, a.Room.Drop(PickupKind.Weapon, (int)WeaponType.Shotgun, 1, a.P.Pos));
        AssertThat(a.P.Left_!.Type).IsEqual(WeaponType.Sidearm);
        a.Step(1, Btn.SwapL);
        AssertThat(a.P.Left_!.Type).IsEqual(WeaponType.Shotgun);
        AssertObject(a.P.Right_!).IsEqual(a.P.Left_!);
        a.Step(1);
        a.Step(1, Btn.SwapL);
        AssertThat(a.P.Left_!.Type).IsEqual(WeaponType.Sidearm);
        AssertObject(a.P.Right_).IsNull();
    }

    [TestCase]
    public void LargeWeaponsWearOutUnlessRepaired()
    {
        foreach (WeaponType w in Enum.GetValues<WeaponType>())
            if (w is not (WeaponType.None or WeaponType.Count)) AssertBool(WeaponInfo.Of(w).Life > 0).IsEqual(WeaponInfo.Of(w).Hands == 2);

        var a = new Arena(WeaponType.Shotgun, WeaponType.Sidearm);
        Weapon gun = a.P.Left_!;
        a.Step(2, Btn.FireL);
        AssertFloat(gun.Condition).IsEqualApprox(1 - 1f / gun.Info.Life, 1e-4f);
        a.P.Give(PickupKind.Ingredient, (int)Ingredient.Chitin, 3);
        a.P.Give(PickupKind.Ingredient, (int)Ingredient.Circuit, 3);
        Recipe repair = Recipe.All.First(r => r.Out == RecipeOut.Repair);
        gun.Condition = 0.1f;
        AssertBool(a.Room.Craft(a.P, repair)).IsTrue();
        AssertFloat(gun.Condition).IsEqualApprox(0.7f, 1e-4f);
        AssertBool(a.Room.Craft(a.P, repair)).IsTrue();
        AssertFloat(gun.Condition).IsEqual(1);
        AssertBool(a.Room.Craft(a.P, repair)).IsFalse();

        gun.Condition = 0.3f;
        a.Room.PutDown(a.P, a.P.Bag.Items.First(i => i.Weapon == gun));
        a.Room.Flush();
        a.Room.Take(a.P, a.Room.Ents.OfType<PickupEnt>().Single());
        gun = a.P.Weapons.Single(w => w.Type == WeaponType.Shotgun);
        AssertFloat(gun.Condition).IsEqualApprox(0.3f, 1e-4f);
        if (a.P.Left_ != gun) a.Room.UseItem(a.P, a.P.Bag.Items.First(i => i.Weapon == gun));
        gun.Condition = 0.001f;
        a.Step(60);
        a.Step(2, Btn.FireL);
        AssertInt(a.P.Weapons.Count).IsEqual(1);
        AssertThat(a.P.Left_!.Type).IsEqual(WeaponType.Sidearm);
    }

    [TestCase]
    public void ItemsNeedSpaceOfTheirOwnShape()
    {
        var bag = new Inventory();
        AssertInt(bag.Add(PickupKind.Module, (int)Module.Plating)).IsEqual(0);
        Item plate = bag.Items[0];
        AssertThat(plate.Zone).IsEqual(Zone.Body);
        AssertBool(bag.Move(plate, Zone.Body, 0, 0, 0)).IsFalse();
        AssertBool(bag.Move(plate, Zone.Hands, 0, 0, 0)).IsFalse();
        AssertBool(bag.Move(plate, Zone.Pack, 6, 5, 0)).IsFalse();
        AssertBool(bag.Move(plate, Zone.Pack, 5, 5, 1)).IsTrue();
        for (int x = 5; x < 8; x++)
        for (int y = 5; y < 7; y++) AssertObject(bag.At(Zone.Pack, x, y)!).IsEqual(plate);
        AssertInt(bag.Add(PickupKind.Ingredient, 0, 25)).IsEqual(0);
        AssertThat(bag.Items.Where(i => i.Kind == PickupKind.Ingredient).Select(i => i.Count).ToArray()).IsEqual(new[] { 10, 10, 5 });
        AssertInt(bag.Add(PickupKind.Module, (int)Module.Capacitor, 99)).IsGreater(70);
        AssertBool(bag.HasRoom(PickupKind.Module, (int)Module.Capacitor)).IsFalse();
        var cells = new HashSet<(Zone, int, int)>();
        foreach (Item i in bag.Items)
            foreach (var (x, y) in i.Cells(i.Rot))
            {
                AssertBool(Inventory.Has(i.Zone, i.X + x, i.Y + y)).IsTrue();
                AssertBool(cells.Add((i.Zone, i.X + x, i.Y + y))).IsTrue();
            }
    }

    [TestCase]
    public void RandomMovesNeverLoseOrOverlapItems()
    {
        var rng = new Bounty.Core.Rng(5);
        for (int run = 0; run < 40; run++)
        {
            var bag = new Inventory();
            for (int i = 0; i < 14; i++)
            {
                var kind = (PickupKind)rng.Range(0, 5);
                bag.Add(kind, kind == PickupKind.Weapon ? rng.Range(1, (int)WeaponType.Count) : kind == PickupKind.Ability ? rng.Range(1, 7) : kind == PickupKind.Medkit ? 0 : rng.Range(0, 5), rng.Range(1, 4));
            }
            int total = bag.Items.Sum(i => i.Count);
            for (int k = 0; k < 150; k++)
            {
                var z = (Zone)rng.Range(0, 3);
                bag.Move(rng.Pick(bag.Items), z, rng.Range(0, 8), rng.Range(0, 9), rng.Range(0, 4));
                var cells = new HashSet<(Zone, int, int)>();
                foreach (Item i in bag.Items)
                    foreach (var (x, y) in i.Cells(i.Rot))
                        AssertBool(Inventory.Has(i.Zone, i.X + x, i.Y + y) && Inventory.Allowed(i.Zone, i) && cells.Add((i.Zone, i.X + x, i.Y + y))).IsTrue();
                AssertInt(bag.Items.Sum(i => i.Count)).IsEqual(total);
            }
        }
    }

    [TestCase]
    public void GearOnlyWorksWhileWorn()
    {
        var a = new Arena(WeaponType.Sidearm);
        a.P.Give(PickupKind.Module, (int)Module.Vital);
        a.P.Give(PickupKind.Ability, (int)Ability.PhaseDash);
        a.P.Give(PickupKind.Ability, (int)Ability.RedKey);
        AssertFloat(a.P.MaxHp).IsEqual(120);
        AssertBool(a.P.Has(Ability.PhaseDash) && a.P.Has(Ability.RedKey)).IsTrue();
        foreach (Item i in a.P.Bag.Items.Where(i => i.Zone == Zone.Body).ToArray()) a.Room.UseItem(a.P, i);
        AssertFloat(a.P.MaxHp).IsEqual(100);
        AssertBool(a.P.Has(Ability.PhaseDash)).IsFalse();
        AssertBool(a.P.Has(Ability.RedKey)).IsTrue();
    }

    [TestCase]
    public void PedestalsNeverRunOutAndDroppedThingsStayDown()
    {
        var a = new Arena(WeaponType.Sidearm);
        PlayerEnt other = a.Player(100, WeaponType.Sidearm);
        PickupEnt key = a.Room.Drop(PickupKind.Ability, (int)Ability.RedKey, 1, a.P.Pos, true);
        a.Room.Flush();
        a.Room.Take(a.P, key);
        AssertObject(RoomSim.Usable(a.Room.Ents, a.P)).IsNull();
        AssertObject(RoomSim.Usable(a.Room.Ents, other)!).IsEqual(key);
        a.Room.Take(other, key);
        AssertBool(other.Has(Ability.RedKey)).IsTrue();

        a.P.Give(PickupKind.Ingredient, 0, 4);
        a.Room.PutDown(a.P, a.P.Bag.Items.First(i => i.Kind == PickupKind.Ingredient));
        a.Room.PutDown(a.P, a.P.Bag.Items[0]);
        a.Room.Flush();
        for (int i = 0; i < 90; i++) { a.Step(1); a.Room.AutoPickup(a.P); }
        AssertInt(a.P.Bag.Count(PickupKind.Ingredient, 0)).IsEqual(0);
        AssertInt(a.P.Weapons.Count).IsEqual(1);
    }

    [TestCase]
    public void MedkitsAreCarriedUntilUsed()
    {
        var a = new Arena(WeaponType.Sidearm);
        a.P.Give(PickupKind.Medkit, 0, 2);
        a.Step(1, Btn.Heal);
        AssertInt(a.P.Bag.Count(PickupKind.Medkit, 0)).IsEqual(2);
        a.P.Hp = 30;
        a.Step(2);
        a.Step(5, Btn.Heal);
        AssertFloat(a.P.Hp).IsEqual(75);
        AssertInt(a.P.Bag.Count(PickupKind.Medkit, 0)).IsEqual(1);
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
    public void LivingWallsHealAndCallPhages()
    {
        var a = new Arena(WeaponType.MachineGun);
        CreatureEnt phage = a.Beast(Species.Phage, 160, 70, false);
        for (int y = 24; y < Floor; y++)
        for (int x = 24; x < 27; x++) a.Room.Grid.SetMat(x, y, Mat.Flesh);
        a.Step(60);
        AssertObject(phage.Target).IsNull();
        a.Step(120, Btn.FireL);
        AssertInt(a.Count(c => c.Mat == Mat.Flesh)).IsLess(18);
        AssertObject(phage.Target).IsEqual(a.P);
        a.Step(300);
        AssertFloat(a.P.Hp).IsLess(100);
        phage.Dead = true;
        a.Step(1100);
        AssertInt(a.Count(c => c.Mat == Mat.Flesh)).IsEqual(18);
    }

    [TestCase]
    public void WoundsWaitForWhoeverStandsInThem()
    {
        var a = new Arena();
        a.Room.Grid.SetMat(12, 28, Mat.Flesh);
        a.Room.Grid.Damage(12, 28, 100);
        a.P.M.Pos.X = 100;
        a.Step(1500);
        AssertThat(a.Room.Grid.At(12, 28).Mat).IsEqual(Mat.Empty);
        a.P.M.Pos.X = 300;
        a.Step(120);
        AssertThat(a.Room.Grid.At(12, 28).Mat).IsEqual(Mat.Flesh);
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
        b.Room.UseItem(b.P, b.P.Bag.Items[1]);
        b.Step(2, Btn.FireR, MathF.Atan2(d.Y, d.X));
        AssertBool(bomb.Dead).IsTrue();
    }

    static ShotEnt Put(Arena a, ShotKind k, Vector2 at, Ent? owner = null)
    {
        ShotEnt s = a.Room.Shoot(owner ?? a.P, k, at, Vector2.Zero, 50, DamageType.Blast, 90, 620);
        a.Room.Flush();
        return s;
    }

    [TestCase]
    public void FreezeRayStopsBodiesAndBladesShatterThem()
    {
        var a = new Arena(WeaponType.FreezeRay);
        CreatureEnt c = a.Beast(Species.Mosshorn, 180, frozen: false);
        c.Hp = c.MaxHp = 1000;
        for (int i = 0; i < 90 && c.Frozen <= 0; i++) a.Step(1, Btn.FireL, MathF.Atan2(c.Pos.Y - a.P.Pos.Y, c.Pos.X - a.P.Pos.X));
        AssertFloat(c.Frozen).IsGreater(0);
        float x = c.Pos.X;
        a.Step(30);
        AssertFloat(MathF.Abs(c.Pos.X - x)).IsLess(3);
        AssertFloat(a.Room.Hurt(c, 20, DamageType.Blade, a.P, Vector2.Zero)).IsGreater(45);
        AssertFloat(c.Frozen).IsEqual(0);
        AssertFloat(a.Room.Hurt(c, 20, DamageType.Blade, a.P, Vector2.Zero)).IsLess(40);
    }

    [TestCase]
    public void FreezeRayTurnsWaterToIceAndLavaToObsidian()
    {
        foreach (var (fluid, mat) in new[] { (Fluid.Water, Mat.Ice), (Fluid.Lava, Mat.Obsidian) })
        {
            var a = new Arena(WeaponType.FreezeRay);
            a.Pool(16, 24, fluid);
            a.Step(50, Btn.FireL, 0.25f);
            AssertInt(a.Count(c => c.Mat == mat)).IsGreater(0);
        }
    }

    [TestCase]
    public void FlameCracksFrozenBodiesAndCooksOffOrdnance()
    {
        float Burned(bool frozen)
        {
            var a = new Arena(WeaponType.FlameThrower);
            CreatureEnt c = a.Beast(Species.Mosshorn, 150);
            c.Hp = c.MaxHp = 1000;
            if (frozen) c.Frozen = 3;
            a.Step(24, Btn.FireL);
            return 1000 - c.Hp;
        }
        AssertFloat(Burned(true)).IsGreater(Burned(false) + 5);

        var b = new Arena(WeaponType.FlameThrower);
        ShotEnt mine = Put(b, ShotKind.Mine, b.P.Pos + new Vector2(60, 0));
        b.Step(40, Btn.FireL);
        AssertBool(mine.Dead).IsTrue();
    }

    [TestCase]
    public void GrenadesGoOffHalfASecondAfterTouchingTheGround()
    {
        var a = new Arena(WeaponType.Grenades);
        a.Step(2, Btn.FireL, -0.5f);
        ShotEnt g = a.Room.Ents.OfType<ShotEnt>().Single();
        int flight = 0, fuse = 0;
        for (; flight < 300 && g.Fuse < 0; flight++) a.Step(1);
        AssertInt(flight).IsBetween(10, 299);
        for (; fuse < 300 && !g.Dead; fuse++) a.Step(1);
        AssertInt(fuse).IsBetween(28, 31);
    }

    [TestCase]
    public void AnyFireSetsGrenadesOffAtOnce()
    {
        var a = new Arena(WeaponType.Sidearm);
        ShotEnt ground = Put(a, ShotKind.Grenade, new Vector2(300, Floor * 8 - 20));
        a.Room.SpreadFire(new Vector2(300, Floor * 8 - 4), 20, 200);
        for (int i = 0; i < 60 && !ground.Dead; i++) a.Step(1);
        AssertBool(ground.Dead).IsTrue();
        AssertFloat(ground.Fuse).IsLess(0);

        foreach (float ahead in new[] { 40f, 90f })
        {
            var b = new Arena(WeaponType.Napalm);
            ShotEnt air = Put(b, ShotKind.Grenade, b.P.Pos + new Vector2(ahead, -2));
            air.Gravity = 0;
            for (int i = 0; i < 40 && !air.Dead; i++) b.Step(1, Btn.FireL, -0.1f);
            AssertBool(air.Dead).OverrideFailureMessage($"napalm at {ahead}").IsTrue();
        }

        var c = new Arena(WeaponType.Sidearm);
        CreatureEnt hot = c.Beast(Species.Bulwark, 200);
        hot.Burn = 5;
        ShotEnt thrown = Put(c, ShotKind.Grenade, hot.Pos - new Vector2(40, 0));
        (thrown.Vel, thrown.Gravity) = (new Vector2(200, 0), 0);
        c.Step(20);
        AssertBool(thrown.Dead).IsTrue();
        AssertFloat(thrown.Fuse).IsLess(0);
    }

    [TestCase]
    public void MinesWaitForCompanyAndIgnoreTheirOwner()
    {
        var a = new Arena(WeaponType.Mines);
        a.Step(2, Btn.FireL, 0.6f);
        a.Step(120);
        ShotEnt mine = a.Room.Ents.OfType<ShotEnt>().Single();
        a.P.M.Pos = a.P.Pos = mine.Pos - new Vector2(0, 8);
        a.Step(60);
        AssertBool(mine.Dead).IsFalse();
        a.P.M.Pos = a.P.Pos = new Vector2(420, a.P.Pos.Y);
        PlayerEnt foe = a.Player(mine.Pos.X + 12);
        a.Step(2);
        AssertBool(mine.Dead).IsTrue();
        AssertFloat(foe.Hp).IsLess(60);
        for (int i = 0; i < 8; i++)
        {
            a.P.Left_!.Mag = 3;
            a.P.Left_.Cooldown = 0;
            a.Step(1, Btn.FireL, 0.6f);
            a.Step(30);
        }
        AssertInt(a.Room.Ents.Count(e => e is ShotEnt { Shot: ShotKind.Mine })).IsEqual(5);
    }

    [TestCase]
    public void SwapGunTradesPlacesWithRivalsAndGrenades()
    {
        var a = new Arena(WeaponType.Swapper);
        PlayerEnt foe = a.Player(220);
        a.Step(40, Btn.FireL);
        AssertFloat(a.P.Pos.X).IsBetween(212, 228);
        AssertFloat(foe.Pos.X).IsBetween(92, 108);

        var b = new Arena(WeaponType.Swapper);
        PlayerEnt rival = b.Player(400);
        ShotEnt g = Put(b, ShotKind.Bomb, new Vector2(200, b.P.Pos.Y), rival);
        g.Gravity = 0;
        b.Step(20, Btn.FireL);
        AssertFloat(b.P.Pos.X).IsGreater(190);
        AssertObject(g.Owner).IsEqual(b.P);
        AssertFloat(g.Pos.X).IsLess(120);
    }

    [TestCase]
    public void DiscsHitHarderAfterBouncing()
    {
        float Hit(float angle, int bounces)
        {
            var a = new Arena(WeaponType.Ricochet);
            CreatureEnt c = a.Beast(Species.Mosshorn, 300);
            c.Hp = c.MaxHp = 1000;
            a.Step(1, Btn.FireL, angle);
            a.Step(1);
            ShotEnt s = a.Room.Ents.OfType<ShotEnt>().Single();
            a.Step(200);
            AssertInt(s.Bounces).IsGreaterEqual(bounces);
            return 1000 - c.Hp;
        }
        float straight = Hit(0.01f, 0), banked = Hit(0.35f, 1);
        AssertFloat(straight).IsGreater(5);
        AssertFloat(banked).IsGreater(straight * 1.1f);
    }

    [TestCase]
    public void EnergyWallsBlockReboundConductAndFade()
    {
        var a = new Arena(WeaponType.WallGun);
        a.Step(2, Btn.FireL);
        a.Step(60);
        AssertInt(a.Count(c => c.Mat == Mat.Energy)).IsGreater(4);
        int at = Array.FindIndex(a.Room.Grid.Cells, c => c.Mat == Mat.Energy) % a.Room.Grid.W;
        AssertBool(a.Room.Sees(a.P.Pos, new Vector2(at * 8 + 60, a.P.Pos.Y))).IsFalse();

        ShotEnt disc = a.Room.Shoot(a.P, ShotKind.Disc, a.P.Pos, new Vector2(330, 0), 10, DamageType.Kinetic, 4);
        a.Room.Flush();
        for (int i = 0; i < 60 && disc.Bounces == 0; i++) a.Room.Tick();
        AssertFloat(disc.Damage).IsEqual(15);

        CreatureEnt c = a.Beast(Species.Mosshorn, at * 8 + 18);
        float hp = c.Hp;
        a.Room.Electrify(new Vector2(at * 8 + 4, a.P.Pos.Y), 10, a.P);
        AssertFloat(c.Hp).IsLess(hp);
        a.Step((int)(RoomSim.WallSeconds * 60) + 10);
        AssertInt(a.Count(c => c.Mat == Mat.Energy)).IsEqual(0);
    }

    [TestCase]
    public void LightningOverchargesMinesAndGrenades()
    {
        foreach (ShotKind k in new[] { ShotKind.Mine, ShotKind.Grenade })
        {
            var a = new Arena(WeaponType.Lightning);
            ShotEnt s = Put(a, k, a.P.Pos + new Vector2(70, 0));
            s.Gravity = 0;
            a.Room.Fx.Clear();
            a.Step(3, Btn.FireL);
            AssertBool(s.Dead).OverrideFailureMessage($"{k} survived").IsTrue();
            AssertBool(a.Room.Fx.Exists(f => f.Kind == FxKind.Combo && f.P == (int)Combo.Overcharge)).IsTrue();
        }
    }

    [TestCase]
    public void BreathRunsOutUnderWaterAndComesBackFast()
    {
        var a = new Arena(WeaponType.Sidearm);
        void Flood(int level)
        {
            for (int y = 24; y < Floor; y++)
            for (int x = 1; x < 63; x++) a.Room.Grid.SetFluid(x, y, Fluid.Water, level);
        }
        Flood(8);
        a.Step((int)(RoomSim.BreathSeconds * 60) - 30);
        AssertFloat(a.P.Breath).IsBetween(0.001f, 0.1f);
        AssertFloat(a.P.Hp).IsEqual(100);
        a.Step(150);
        AssertFloat(a.P.Hp).IsBetween(60, 99);
        Flood(0);
        a.Step((int)(RoomSim.BreathRefill * 60) + 5);
        AssertFloat(a.P.Breath).IsEqual(1);
    }

    [TestCase]
    public void ACliffCannotBeClimbedByKickingOffIt()
    {
        var a = new Arena(WeaponType.Sidearm);
        a.P.M.Pos = a.P.Pos = new Vector2(14, a.P.Pos.Y);
        float floor = a.P.Pos.Y, top = floor;
        for (int i = 0; i < 1200; i++)
        {
            a.Step(1, Btn.Left | (i % 8 < 4 ? Btn.Jump : Btn.None));
            top = MathF.Min(top, a.P.Pos.Y);
        }
        AssertFloat(floor - top).IsLess(72);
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
            v.Give(PickupKind.Ingredient, 0, 3);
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
        foreach (Ability ab in new[] { Ability.PhaseDash, Ability.GravBoots, Ability.ThermalShell, Ability.GreenKey })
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
    public void LaddersAreClimbedStoodOnAndJumpedFrom()
    {
        var a = new Arena();
        for (int y = 18; y < Floor; y++)
        for (int x = 20; x < 22; x++) a.Room.Grid.SetMat(x, y, Mat.Ladder);
        for (int x = 14; x < 30; x++)
            if (x is < 20 or > 21) a.Room.Grid.SetMat(x, 18, Mat.Hull);
        a.P.M.Pos.X = 163;
        a.Step(30, Btn.Up);
        AssertBool(a.P.M.Climb).IsTrue();
        AssertFloat(a.P.M.Pos.X).IsEqual(168);
        float held = a.P.M.Pos.Y;
        a.Step(30);
        AssertFloat(a.P.M.Pos.Y).IsEqual(held);
        a.Step(90, Btn.Up);
        AssertBool(a.P.M.Ground && !a.P.M.Climb).IsTrue();
        AssertFloat(a.P.M.Pos.Y).IsEqual(18 * 8 - 10);
        a.Step(20, Btn.Down);
        AssertBool(a.P.M.Climb).IsTrue();
        a.Step(12, Btn.Jump | Btn.Right);
        AssertBool(a.P.M.Climb).IsFalse();
        AssertFloat(a.P.M.Pos.X).IsGreater(180);
        a.Step(60);
        AssertFloat(a.P.M.Pos.Y).IsEqual(Floor * 8 - 10);
    }

    [TestCase]
    public void LockedHatchesHoldTheirWeight()
    {
        float Fall(int abilities)
        {
            var g = new TileGrid(64, 36);
            var gates = new[] { new Gate(Ability.RedKey, 80, 160, 160, 176) };
            var m = new MoveState { Pos = new Vector2(120, 60) };
            for (int i = 0; i < 60; i++) PlayerMove.Step(ref m, default, g, gates, abilities);
            AssertBool(m.Ground || abilities != 0).IsTrue();
            return m.Pos.Y;
        }
        AssertFloat(Fall(0)).IsEqual(150);
        AssertFloat(Fall(1 << (int)Ability.RedKey)).IsGreater(200);
    }

    [TestCase]
    public void CraftingConsumesIngredients()
    {
        var a = new Arena(WeaponType.Sidearm);
        Recipe r = Recipe.All.First(x => x.Out == RecipeOut.UpgradeLeft);
        AssertBool(a.Room.Craft(a.P, r)).IsFalse();
        foreach (var (item, n) in r.Cost) a.P.Give(PickupKind.Ingredient, (int)item, n);
        AssertBool(a.Room.Craft(a.P, r)).IsTrue();
        AssertInt(a.P.Weapons[0].Level).IsEqual(2);
        AssertInt(a.P.Bag.Items.Count).IsEqual(1);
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
        p.Give(PickupKind.Weapon, (int)WeaponType.Sidearm);
        p.Hp = p.MaxHp = 1e6f;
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

    [TestCase]
    public void SwappingWithAMissileLeavesNobodyWithoutAHealthNumber()
    {
        var a = new Arena(WeaponType.Swapper);
        CreatureEnt foe = a.Beast(Species.Mosshorn, 300);
        ShotEnt missile = a.Room.Shoot(foe, ShotKind.Missile, new Vector2(120, Floor * 8 - 30), new Vector2(50, 0), 40, DamageType.Blast);
        a.Room.Flush();
        AssertThat(a.Room.SwapPlaces(a.P, missile)).IsTrue();
        for (int i = 0; i < 200; i++) a.Room.Tick();
        AssertThat(missile.Dead).IsTrue();
        AssertThat(float.IsFinite(a.P.Hp) && float.IsFinite(foe.Hp)).IsTrue();
    }
}
