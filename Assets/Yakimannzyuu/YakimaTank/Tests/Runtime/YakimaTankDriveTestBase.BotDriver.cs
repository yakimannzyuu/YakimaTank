using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Bot = Yakimannzyuu.YakimaTank.YakimaTankBotModeSettings;
using Driver = Yakimannzyuu.YakimaTank.YakimaTankBotDriver;
using Life = Yakimannzyuu.YakimaTank.YakimaTankLife;
using Reset = Yakimannzyuu.YakimaTank.YakimaTankResetController;
using Sync = Yakimannzyuu.YakimaTank.YakimaTankVehicleSync;
using Weapon = Yakimannzyuu.YakimaTank.YakimaTankWeaponSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// Bot の操作資格・入力元・採用入力（#6 の B1）。2 行のパネルの中の Bot の部品を、<see cref="PlaceWithPanel"/> の 2 台につないで動かす。
    /// 経路を入れないので巡回は動かず、走行の要求は、それが使う入口（<see cref="Driver._SetDriveRequest"/>）へ試験から入れる。攻撃の要求には入口がないので、変数に直接入れる。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private const string BaselineName = "_baseline";

        private UdonBehaviour BotDriver(int index)
        {
            return PanelRow(index).transform.Find(YakimaTankBotPanelPlacement.DriverName).GetComponent<UdonBehaviour>();
        }

        /// <summary>今の状態で確かめ直した、保留の理由。</summary>
        private int DriverHold(int index = 0)
        {
            BotDriver(index).SendCustomEvent(nameof(Driver._Refresh));
            return Read<int>(BotDriver(index), nameof(Driver.holdReason));
        }

        private int Discards => Read<int>(BotDriver(0), nameof(Driver.discards));

        private bool RequestDrive(float throttle, float steer, float brake)
        {
            UdonBehaviour driver = BotDriver(0);
            foreach ((string name, float value) in new[] { ("botThrottle", throttle), ("botSteer", steer), ("botBrake", brake) })
            {
                string param = "__0_" + name + "__param";
                Assert.That(driver.GetProgramVariableType(param), Is.Not.Null, "Bot の部品に " + param + " の変数がない");
                driver.SetProgramVariable(param, value);
            }

            return CallReturning<bool>(driver, "__0_" + nameof(Driver._SetDriveRequest));
        }

        private void RequestAttack()
        {
            UdonBehaviour driver = BotDriver(0);
            driver.SetProgramVariable(nameof(Driver.aimYawRequest), 30f);
            driver.SetProgramVariable(nameof(Driver.aimPitchRequest), 5f);
            driver.SetProgramVariable(nameof(Driver.fireRequest), true);
        }

        private void AssertDriveRequest(float throttle, float steer, float brake, string message)
        {
            UdonBehaviour driver = BotDriver(0);
            Assert.That(new[] { nameof(Driver.throttleRequest), nameof(Driver.steerRequest), nameof(Driver.brakeRequest) }.Select(n => Read<float>(driver, n)),
                Is.EqualTo(new[] { throttle, steer, brake }), message + "（走行の要求）");
        }

        private void AssertAttackRequest(bool requested, string message)
        {
            UdonBehaviour driver = BotDriver(0);
            Assert.That(Read<float>(driver, nameof(Driver.aimYawRequest)), Is.EqualTo(requested ? 30f : 0f), message + "（照準の要求）");
            Assert.That(Read<float>(driver, nameof(Driver.aimPitchRequest)), Is.EqualTo(requested ? 5f : 0f), message + "（照準の要求）");
            Assert.That(Flag(driver, nameof(Driver.fireRequest)), Is.EqualTo(requested), message + "（発射の要求）");
        }

        private void AssertAdopted(int source, float throttle, float steer, float brake, string message)
        {
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.adoptedInputSource)), Is.EqualTo(source), message + "（入力元）");
            Assert.That(new[] { nameof(YakimaTankVehicle.throttleInput), nameof(YakimaTankVehicle.steerInput), nameof(YakimaTankVehicle.brakeInput) }
                .Select(n => Read<float>(_vehicle, n)), Is.EqualTo(new[] { throttle, steer, brake }), message + "（採用入力）");
        }

        private IEnumerator SelectMode(int mode)
        {
            PressPanel(PanelButton(0, mode));
            SendBot();
            Assert.That(BotMode(0), Is.EqualTo(mode), "モードが変わらない（判定にならない）");
            yield return PhysicsSeconds(0.1f);
        }

        /// <summary>移動だけを選び、走行の要求を採用した所まで進める。</summary>
        private IEnumerator StartBotDrive(string message)
        {
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), message + "：資格が成り立たない");
            Assert.That(RequestDrive(0.5f, 0.25f, 0f), Is.True, message + "：要求を受けない");
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0.5f, 0.25f, 0f, message);
        }

        [UnityTest]
        public IEnumerator Botの資格は条件が1つ欠けるとその理由で保留し全部そろうと成立する()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldModeNone), "モードなし");
            yield return SelectMode(Bot.ModeMove);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "全部の条件がそろった");

            // 1 つだけ崩し、同じフレームの中で戻す。
            void Holds(UdonBehaviour target, string name, object value, int expected, string message)
            {
                object before = target.GetProgramVariable(name);
                target.SetProgramVariable(name, value);
                int hold = DriverHold();
                target.SetProgramVariable(name, before);
                Assert.That(hold, Is.EqualTo(expected), message);
                Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), message + "を戻した後（判定にならない）");
            }

            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            Holds(seat, nameof(YakimaTankSeat.occupantId), a.playerId, Driver.HoldBoarding, "座席の通知だけ");
            Holds(SyncUdon, nameof(Sync.driverId), a.playerId, Driver.HoldBoarding, "同期した運転手だけ");
            seat.SetProgramVariable(nameof(YakimaTankSeat.occupantId), a.playerId);
            SyncUdon.SetProgramVariable(nameof(Sync.driverId), a.playerId);
            int occupied = DriverHold();
            seat.SetProgramVariable(nameof(YakimaTankSeat.occupantId), YakimaTankSeat.NoPlayer);
            SyncUdon.SetProgramVariable(nameof(Sync.driverId), Sync.NoPlayer);
            Assert.That(occupied, Is.EqualTo(Driver.HoldOccupied), "有人");

            UdonBehaviour[] regions = Regions(_vehicleRoot);
            for (int index = 0; index < regions.Length; index++)
            {
                Holds(regions[index], BaselineName, Reset.BaselineUnverified, Driver.HoldUnconfirmedState, RegionNames[index] + "の基準が未確定");
            }

            Holds(LifeUdon, nameof(Life.health), 0, Driver.HoldDestroyed, "HP 0");
            Holds(_bot, nameof(Bot.settingsState), Bot.StateHandover, Driver.HoldSettings, "設定が未確定");
            Holds(_reset, nameof(Reset.request), Reset.Unknown, Driver.HoldReset, "R が未知");
            Holds(BotDriver(0), nameof(Driver.vehicleIndex), 5, Driver.HoldMisconfigured, "一覧にない番号");
            Holds(SyncUdon, nameof(Sync.vehicleIndex), 1, Driver.HoldMisconfigured, "車両の側の番号と違う");

            Session.SetOwner(a, Regions(_vehicleRoot)[2].gameObject);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldSplitOwnership), "武器だけがほかの人の物");
            WeaponUdon.SetProgramVariable(nameof(Weapon.isOwnerMode), true);
            int stale = DriverHold();
            WeaponUdon.SetProgramVariable(nameof(Weapon.isOwnerMode), false);
            Assert.That(stale, Is.EqualTo(Driver.HoldSplitOwnership), "武器の所有権を失った通知が届く前");

            yield return GiveVehicle(a, _vehicleRoot);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNotOwner), "車両がほかの人の物");
            foreach (UdonBehaviour region in regions)
            {
                region.SetProgramVariable(nameof(Sync.isOwnerMode), true);
            }

            stale = DriverHold();
            foreach (UdonBehaviour region in regions)
            {
                region.SetProgramVariable(nameof(Sync.isOwnerMode), false);
            }

            Assert.That(stale, Is.EqualTo(Driver.HoldNotOwner), "車体の所有権を失った通知が届く前");
            yield return GiveVehicle(Networking.LocalPlayer, _vehicleRoot);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "所有権が戻った");

            // 相手の車両の武器だけが、最新の R を終えていない。
            Session.SetOwner(a, Regions(_other)[2].gameObject);
            yield return WaitSettle();
            InjectRequest(a.playerId, 0);
            yield return WaitSettle();
            AssertHeld(Reset.HoldResetInProgress, 1, "1 台が未完（判定にならない）");
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldReset), "ほかの車両が R を終えていない");
            InjectRegion(_other, 2, a.playerId, 1);
            yield return WaitSettle();
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "全車が R を終えた");
        }

        [UnityTest]
        public IEnumerator 経路がなければ移動も攻撃も選んだだけではBotの要求と採用入力と照準と発射は0のままで目標のない攻撃の要求では撃たない([Values(Bot.ModeMove, Bot.ModeAttack)] int mode)
        {
            yield return PlaceWithPanel();
            string aims = Aims();
            Vector3 position = _vehicleRoot.transform.position;
            yield return SelectMode(mode);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "資格が成り立たない（判定にならない）");
            yield return PhysicsSeconds(1f);
            AssertDriveRequest(0f, 0f, 0f, "選んだだけ");
            AssertAttackRequest(false, "選んだだけ");
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "選んだだけ");

            RequestAttack();
            yield return PhysicsSeconds(1f);
            AssertAttackRequest(true, "要求を入れた（判定にならない）");
            Assert.That(Aims(), Is.EqualTo(aims), "照準か発射が動いた");
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, position), Is.LessThan(0.02f), "動いた");

            // Bot の入力は同期しない（D9-A）。
            Assert.That(RequestDrive(1f, 0.5f, 0f), Is.True);
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 1f, 0.5f, 0f, "要求を入れた（判定にならない）");
            SyncUdon.OnPreSerialization();
            Assert.That(new[] { nameof(Sync.syncThrottle), nameof(Sync.syncSteer), nameof(Sync.syncBrake), nameof(Sync.syncEngineRpm) }.Select(n => Read<float>(SyncUdon, n)),
                Is.All.EqualTo(0f), "Bot の入力を送る値に載せた");
        }

        [UnityTest]
        public IEnumerator Botの要求は採用のときに有限でない値を中立にして範囲に収めモードの変更では不要になった要求だけを捨てる()
        {
            yield return PlaceWithPanel();
            yield return SelectMode(Bot.ModeAttack);
            foreach (float broken in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                Assert.That(RequestDrive(broken, 0.5f, broken), Is.True);
                yield return PhysicsSeconds(0.05f);
                AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0.5f, 0f, broken.ToString());
            }

            Assert.That(RequestDrive(3f, -3f, 3f), Is.True);
            yield return PhysicsSeconds(0.05f);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 1f, -1f, 1f, "範囲の外");

            yield return StartBotDrive("攻撃もする");
            RequestAttack();
            int discards = Discards;
            yield return SelectMode(Bot.ModeMove);
            AssertAttackRequest(false, "2→1");
            AssertDriveRequest(0.5f, 0.25f, 0f, "2→1");
            Assert.That(Discards, Is.EqualTo(discards), "2→1 で走行の要求まで捨てた");

            yield return SelectMode(Bot.ModeAttack);
            AssertDriveRequest(0.5f, 0.25f, 0f, "1→2");
            RequestAttack();
            yield return SelectMode(Bot.ModeNone);
            AssertDriveRequest(0f, 0f, 0f, "2→0");
            AssertAttackRequest(false, "2→0");
            AssertAdopted(YakimaTankVehicle.InputSourceDirect, 0f, 0f, 0f, "2→0");
            Assert.That(RequestDrive(1f, 0f, 0f), Is.False, "なしで要求を受けた");

            // Bot の部品があっても、「なし」なら外部の直接の要求は従来どおり効く。
            SetInput(0f, 1f, 0f);
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceDirect, 0f, 1f, 0f, "なしの直接の要求");
            yield return SelectMode(Bot.ModeMove);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "直接の入力が Bot に残った");
            SetInput(1f, 1f, 1f);
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "Bot の間の直接の要求");
            yield return SelectMode(Bot.ModeNone);
            AssertAdopted(YakimaTankVehicle.InputSourceDirect, 0f, 0f, 0f, "Bot の間の直接の要求を後から使った");
        }

        [UnityTest]
        public IEnumerator 人が乗るとBotは止まって人の入力を消さず降りると要求のないまま現在地で資格が戻る()
        {
            yield return PlaceWithPanel();
            yield return SelectMode(Bot.ModeMove);
            yield return StartBotDrive("乗る前");
            yield return PhysicsSeconds(1f);

            yield return Board();
            StopAdapters();
            SetControl(0.75f, YakimaTankControlState.GearForward, -0.5f, 0f);
            for (int step = 0; step < 10; step++)
            {
                yield return PhysicsSeconds(0.05f);
                AssertAdopted(YakimaTankVehicle.InputSourceManual, 0.75f, -0.5f, 0f, $"乗った後 {step} 回目");
            }

            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldOccupied));
            AssertDriveRequest(0f, 0f, 0f, "有人");
            Assert.That(RequestDrive(1f, 1f, 1f), Is.False, "有人で要求を受けた");

            // 有人のままモードを変えて止める処理が走っても、人の入力は残る。
            yield return SelectMode(Bot.ModeNone);
            AssertAdopted(YakimaTankVehicle.InputSourceManual, 0.75f, -0.5f, 0f, "有人でなしにした");
            yield return SelectMode(Bot.ModeMove);
            AssertAdopted(YakimaTankVehicle.InputSourceManual, 0.75f, -0.5f, 0f, "有人で移動だけにした");

            var spawn = Read<Vector3>(_vehicle, nameof(YakimaTankVehicle.spawnPosition));
            int generation = Read<int>(_vehicle, nameof(YakimaTankVehicle.generation));
            yield return Exit();
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "人の入力が Bot に残った");
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.generation)), Is.EqualTo(generation), "降車で開始姿勢へ戻した");
            Assert.That(Vector3.Distance(Body.position, spawn), Is.GreaterThan(0.3f), "現在地にいない");
            yield return StartBotDrive("降りた後");
        }

        [UnityTest]
        public IEnumerator 破壊で要求を捨てて止まり通常の復活と全車リセットの後は最新のモードで資格が戻り同じRと改訂の受け直しでは捨てない()
        {
            yield return PlaceWithPanel();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 1f));
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return SelectMode(Bot.ModeMove);
            yield return StartBotDrive("破壊の前");
            RequestAttack();
            DestroyByHits(1);
            yield return PhysicsSeconds(0.1f);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldDestroyed));
            AssertDriveRequest(0f, 0f, 0f, "破壊");
            AssertAttackRequest(false, "破壊");
            AssertAdopted(YakimaTankVehicle.InputSourceBlocked, 0f, 0f, 0f, "破壊");
            Assert.That(RequestDrive(1f, 0f, 0f), Is.False, "破壊中に要求を受けた");
            yield return SelectMode(Bot.ModeAttack);

            yield return WaitFor(() => Health > 0, 5f);
            Assert.That(RespawnGeneration, Is.EqualTo(1), "復活しない（判定にならない）");
            yield return PhysicsSeconds(0.1f);
            Assert.That(Read<int>(BotDriver(0), "_seenMode"), Is.EqualTo(Bot.ModeAttack), "破壊中に選んだモードを使わない");
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "復活の後");
            yield return StartBotDrive("復活の後");

            // 健在のままの手動リセット。R の完了までと完了の後に、前の要求を使わない。
            RequestAttack();
            int discards = Discards;
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "R が進まない（判定にならない）");
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldReset), "全車の完了を見届ける前");
            AssertDriveRequest(0f, 0f, 0f, "新しい R");
            AssertAttackRequest(false, "新しい R");
            Assert.That(Discards, Is.GreaterThan(discards), "新しい R で捨てた数が進まない");
            yield return WaitSettle();
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "全車の完了の後");
            yield return StartBotDrive("全車の完了の後");

            // 同じ R と同じ設定を受け直す。
            RequestAttack();
            discards = Discards;
            yield return GiveReset(a);
            yield return GiveBot(a);
            for (int count = 0; count < 3; count++)
            {
                InjectReset(1);
                ReceiveBot(BotArray(nameof(Bot.acceptedEntries)));
                yield return PhysicsSeconds(0.1f);
            }

            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "受け直した後（判定にならない）");
            Assert.That(Discards, Is.EqualTo(discards), "同じ R か改訂の受け直しで捨てた");
            AssertDriveRequest(0.5f, 0.25f, 0f, "受け直した後");
            AssertAttackRequest(true, "受け直した後");

            // 見ない間に別のモードを通って同じモードへ戻った設定では、前の要求を続けない。
            int revision = BotRevision(0);
            ReceiveBot(BotRows((revision + 2, Bot.ModeAttack), (0, 0)));
            yield return PhysicsSeconds(0.1f);
            AssertDriveRequest(0f, 0f, 0f, "同じモードで改訂が進んだ");

            // 間に「なし」を通ったかもしれないので、違うモードでも改訂が 2 つ進んだら続けない。
            yield return StartBotDrive("改訂が進んだ後");
            ReceiveBot(BotRows((revision + 4, Bot.ModeMove), (0, 0)));
            yield return PhysicsSeconds(0.1f);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "改訂が 2 つ進んだ後（判定にならない）");
            AssertDriveRequest(0f, 0f, 0f, "違うモードで改訂が 2 つ進んだ");
        }

        [UnityTest]
        public IEnumerator 外部のUdonからSetDriveInputを呼ぶと要求だけが変わり次の物理の更新で採用する()
        {
            yield return Place(withPlayer: true);
            foreach ((string name, float value) in new[] { ("throttle", 1f), ("steer", 0.5f), ("brake", 0.25f) })
            {
                string param = "__0_" + name + "__param";
                Assert.That(_vehicle.GetProgramVariableType(param), Is.Not.Null, param + " の変数がない");
                _vehicle.SetProgramVariable(param, value);
            }

            _vehicle.SendCustomEvent("__0_" + nameof(YakimaTankVehicle.SetDriveInput));
            Assert.That(Read<float>(_vehicle, nameof(YakimaTankVehicle.directThrottle)), Is.EqualTo(1f), "要求");
            Assert.That(Read<float>(_vehicle, nameof(YakimaTankVehicle.throttleInput)), Is.EqualTo(0f), "呼んだだけで採用した");
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceDirect, 1f, 0.5f, 0.25f, "物理の更新の後");
        }

        [UnityTest]
        public IEnumerator 所有者が代わるか設定の確定を失うとBotの要求を捨てて止まり直接の要求へも戻さず戻れば要求のないまま資格が成り立つ()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return SelectMode(Bot.ModeMove);
            yield return StartBotDrive("移る前");

            // 武器だけが移った。
            Session.SetOwner(a, Regions(_vehicleRoot)[2].gameObject);
            yield return PhysicsSeconds(0.1f);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldSplitOwnership));
            AssertAdopted(YakimaTankVehicle.InputSourceBlocked, 0f, 0f, 0f, "所有の分割");
            Assert.That(RequestDrive(1f, 0f, 0f), Is.False, "所有の分割で要求を受けた");

            yield return GiveVehicle(a, _vehicleRoot);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNotOwner));
            AssertAdopted(YakimaTankVehicle.InputSourceNone, 0f, 0f, 0f, "前の担当");
            Assert.That(OwnerId(_vehicleRoot), Is.EqualTo(a.playerId), "Bot の部品が所有権を取り返した");

            yield return GiveVehicle(Networking.LocalPlayer, _vehicleRoot);
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "新しい担当");
            yield return StartBotDrive("新しい担当");

            // 更新の間に所有権が往復した。資格の変化としては見えないが、前の要求は続けない。
            Session.SetOwner(a, _vehicleRoot);
            Session.SetOwner(Networking.LocalPlayer, _vehicleRoot);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "往復した後（判定にならない）");
            AssertDriveRequest(0f, 0f, 0f, "所有権の往復");
            yield return StartBotDrive("往復した後");

            _bot.SetProgramVariable(nameof(Bot.settingsState), Bot.StateHandover);
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(0.1f);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldSettings));
            AssertDriveRequest(0f, 0f, 0f, "設定の確定を失った");
            AssertAdopted(YakimaTankVehicle.InputSourceBlocked, 0f, 0f, 0f, "設定の確定を失った");
            _bot.SetProgramVariable(nameof(Bot.settingsState), Bot.StateConfirmed);
            yield return PhysicsSeconds(0.1f);
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "設定が確定に戻った");
        }

        private int AlignRequests => Read<int>(BotDriver(0), nameof(Driver.alignRequests));

        [UnityTest]
        public IEnumerator 空席で武器だけがほかの人の物なら保留のまま待ってから1回だけ車体のオーナーへ合わせ武器の状態を引き継いで資格が戻り取り合わない()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            GameObject weapon = Regions(_vehicleRoot)[2].gameObject;
            yield return SelectMode(Bot.ModeMove);
            yield return StartBotDrive("移る前");
            int epoch = Read<int>(SyncUdon, nameof(Sync.epoch));

            Session.SetOwner(a, weapon);
            yield return null;
            InjectWeapon(WeaponUdon, Time.realtimeSinceStartup, 20f, 0f, true, 0, Vector3.zero, Vector3.zero, 0);
            float begin = Time.realtimeSinceStartup;
            while (OwnerId(weapon) == a.playerId && Time.realtimeSinceStartup < begin + 10f)
            {
                Assert.That(DriverHold(), Is.EqualTo(Driver.HoldSplitOwnership), "合わせる途中");
                Assert.That(RequestDrive(1f, 0f, 0f), Is.False, "合わせる途中に要求を受けた");
                AssertDriveRequest(0f, 0f, 0f, "合わせる途中");
                yield return null;
            }

            Assert.That(OwnerId(weapon), Is.EqualTo(LocalId), "武器の所有を合わせない");
            Assert.That(Time.realtimeSinceStartup - begin, Is.GreaterThan(YakimaTankSeat.OwnershipTimeout - 0.5f), "乗車か交代の途中かもしれない間に合わせた");
            yield return PhysicsSeconds(0.1f);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "合わせた後");
            AssertAdopted(YakimaTankVehicle.InputSourceBot, 0f, 0f, 0f, "合わせた後");
            Assert.That(Read<float>(WeaponUdon, nameof(Weapon.yaw)), Is.EqualTo(20f).Within(0.5f), "前のオーナーの砲塔の角度を引き継がない");
            Assert.That(Read<int>(SyncUdon, nameof(Sync.epoch)), Is.EqualTo(epoch), "車体の所有まで動かした");
            yield return StartBotDrive("合わせた後");
            yield return PhysicsSeconds(YakimaTankSeat.OwnershipTimeout + 0.5f);
            Assert.That(AlignRequests, Is.EqualTo(1), "そろった後も要求した");

            // もう一度移っても、すぐには取り返さない。その間の乗車は、座席の移譲がそのまま使う。
            Session.SetOwner(a, weapon);
            yield return PhysicsSeconds(1f);
            Assert.That(OwnerId(weapon), Is.EqualTo(a.playerId), "すぐに取り返した");
            yield return Board();
            yield return PhysicsSeconds(YakimaTankSeat.OwnershipTimeout + 0.5f);
            Assert.That(OwnerId(weapon), Is.EqualTo(LocalId), "乗車で武器の所有が来ない");
            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.True, "降ろされた");
            Assert.That(AlignRequests, Is.EqualTo(1), "座席の移譲でそろった後に要求した");
        }

        /// <summary>待つ時間は、数えた秒数を直接入れて縮める。条件が崩れていれば、次の更新で要求せずに 0 へ戻る。</summary>
        [UnityTest]
        public IEnumerator 有人や乗車待ちや所有者交代の途中や資格のほかの条件が欠けた間は武器の所有を合わせに行かない()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            GameObject weapon = Regions(_vehicleRoot)[2].gameObject;
            UdonBehaviour driver = BotDriver(0);
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            yield return SelectMode(Bot.ModeMove);
            Session.SetOwner(a, weapon);
            yield return PhysicsSeconds(0.1f);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldSplitOwnership), "分かれない（判定にならない）");
            Assert.That(Read<float>(driver, nameof(Driver.splitSeconds)), Is.GreaterThan(0f), "数え始めない（判定にならない）");

            IEnumerator Waits(string message)
            {
                driver.SetProgramVariable(nameof(Driver.splitSeconds), YakimaTankSeat.OwnershipTimeout);
                yield return null;
                yield return null;
                Assert.That(AlignRequests, Is.EqualTo(0), message + "：要求した");
                Assert.That(OwnerId(weapon), Is.Not.EqualTo(LocalId), message + "：武器の所有を取った");
                Assert.That(Read<float>(driver, nameof(Driver.splitSeconds)), Is.EqualTo(0f), message + "：数えた時間が残った");
            }

            seat.SetProgramVariable(nameof(YakimaTankSeat.occupantId), a.playerId);
            yield return Waits("座席の通知だけ");
            SyncUdon.SetProgramVariable(nameof(Sync.driverId), a.playerId);
            yield return Waits("有人");
            seat.SetProgramVariable(nameof(YakimaTankSeat.occupantId), YakimaTankSeat.NoPlayer);
            yield return Waits("同期した運転手だけ");
            SyncUdon.SetProgramVariable(nameof(Sync.driverId), Sync.NoPlayer);

            object baseline = WeaponUdon.GetProgramVariable(BaselineName);
            WeaponUdon.SetProgramVariable(BaselineName, Reset.BaselineUnverified);
            yield return Waits("武器の状態が未確定");
            WeaponUdon.SetProgramVariable(BaselineName, baseline);

            _bot.SetProgramVariable(nameof(Bot.settingsState), Bot.StateHandover);
            yield return Waits("設定が未確定");
            _bot.SetProgramVariable(nameof(Bot.settingsState), Bot.StateConfirmed);

            LifeUdon.SetProgramVariable(nameof(Life.health), 0);
            yield return Waits("破壊中");
            LifeUdon.SetProgramVariable(nameof(Life.health), 100);

            yield return SelectMode(Bot.ModeNone);
            yield return Waits("モードなし");
            yield return SelectMode(Bot.ModeMove);

            // 車体もほかの人の物になった。戻ってきた直後は、武器が後から届く途中かもしれないので数え直す。
            Session.SetOwner(a, _vehicleRoot);
            yield return Waits("車体もほかの人の物");
            Assert.That(OwnerId(_vehicleRoot), Is.EqualTo(a.playerId), "車体を取りに行った");
            Session.SetOwner(Networking.LocalPlayer, _vehicleRoot);
            yield return null;
            yield return null;
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldSplitOwnership), "車体だけが戻った（判定にならない）");

            // 更新の間に車体の所有が往復した。資格の変化としては見えないので、車体の世代で数え直す。
            int epoch = Read<int>(SyncUdon, nameof(Sync.epoch));
            driver.SetProgramVariable(nameof(Driver.splitSeconds), YakimaTankSeat.OwnershipTimeout);
            Session.SetOwner(a, _vehicleRoot);
            Session.SetOwner(Networking.LocalPlayer, _vehicleRoot);
            Assert.That(Read<int>(SyncUdon, nameof(Sync.epoch)), Is.Not.EqualTo(epoch), "車体の世代が進まない（判定にならない）");
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldSplitOwnership), "往復した後（判定にならない）");
            yield return null;
            Assert.That(AlignRequests, Is.EqualTo(0), "車体の所有が往復した直後に要求した");
            Assert.That(Read<float>(driver, nameof(Driver.splitSeconds)), Is.LessThan(1f), "車体の所有が往復しても数え直さない");

            // 数えている間に武器が別の人へ移った。
            driver.SetProgramVariable(nameof(Driver.splitSeconds), YakimaTankSeat.OwnershipTimeout);
            Session.SetOwner(b, weapon);
            yield return null;
            Assert.That(AlignRequests, Is.EqualTo(0), "別の人へ移る途中に要求した");
            Assert.That(OwnerId(weapon), Is.EqualTo(b.playerId), "別の人へ移る途中に取った");

            // 手動リセットの途中。武器だけが最新の R を終えていない。
            InjectRequest(a.playerId, 0);
            yield return WaitSettle();
            Assert.That(RequestNumber, Is.EqualTo(1), "R が進まない（判定にならない）");
            yield return Waits("手動リセットの途中");
            InjectRegion(_vehicleRoot, 2, b.playerId, 1);
            yield return WaitSettle();

            // 欠けた条件が全部戻れば、合わせる。
            driver.SetProgramVariable(nameof(Driver.splitSeconds), YakimaTankSeat.OwnershipTimeout);
            yield return null;
            yield return null;
            Assert.That(OwnerId(weapon), Is.EqualTo(LocalId), "条件が戻っても合わせない");
            Assert.That(AlignRequests, Is.EqualTo(1));
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldNone), "合わせた後");
        }

        /// <summary>
        /// 座ったまま所有権を失うと、通知が届いた時に降ろされる。届く前の、オーナーと着席の印だけが残った間を、印を直接入れて作る。
        /// </summary>
        [UnityTest]
        public IEnumerator 座っていても車体と武器の実際の所有がそろわない間は走行も照準も発射もせずそろえば動く()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            UdonBehaviour[] regions = Regions(_vehicleRoot);
            StopAdapters();
            Part(typeof(YakimaTankControlState)).SetProgramVariable(nameof(YakimaTankControlState.turretYawInput), 0.5f);
            SetControl(1f, YakimaTankControlState.GearForward, 0.5f, 0f);

            void MarkSeated(bool seated)
            {
                seat.SetProgramVariable(nameof(YakimaTankSeat.localSeated), seated);
                _vehicle.SetProgramVariable(nameof(YakimaTankVehicle.localDriverSeated), seated);
                HoldFire(seated);
            }

            foreach (int lost in new[] { 2, 0 })
            {
                Session.SetOwner(a, regions[lost].gameObject);
                yield return null;
                regions[lost].SetProgramVariable(nameof(Sync.isOwnerMode), true);
                _vehicle.SetProgramVariable(nameof(YakimaTankVehicle.hasAuthority), true);
                MarkSeated(true);
                float yaw = Read<float>(WeaponUdon, nameof(Weapon.yaw));
                yield return PhysicsSeconds(0.2f);
                yield return null;
                int source = Read<int>(_vehicle, nameof(YakimaTankVehicle.adoptedInputSource));
                float throttle = Read<float>(_vehicle, nameof(YakimaTankVehicle.throttleInput));
                float turned = Read<float>(WeaponUdon, nameof(Weapon.yaw)) - yaw;
                int fired = FireNumber;

                // 作った印は、判定の前に戻す。
                MarkSeated(false);
                regions[lost].SetProgramVariable(nameof(Sync.isOwnerMode), false);
                _vehicle.SetProgramVariable(nameof(YakimaTankVehicle.hasAuthority), lost != 0);
                Assert.That(source, Is.EqualTo(YakimaTankVehicle.InputSourceBlocked), RegionNames[lost] + "を失った：入力元");
                Assert.That(throttle, Is.EqualTo(0f), RegionNames[lost] + "を失った：走行");
                Assert.That(turned, Is.EqualTo(0f), RegionNames[lost] + "を失った：照準");
                Assert.That(fired, Is.EqualTo(0), RegionNames[lost] + "を失った：発射");
                yield return GiveVehicle(Networking.LocalPlayer, _vehicleRoot);
            }

            MarkSeated(true);
            yield return PhysicsSeconds(0.2f);
            yield return null;
            int ownedSource = Read<int>(_vehicle, nameof(YakimaTankVehicle.adoptedInputSource));
            float ownedYaw = Read<float>(WeaponUdon, nameof(Weapon.yaw));
            int ownedFire = FireNumber;
            MarkSeated(false);
            Assert.That(ownedSource, Is.EqualTo(YakimaTankVehicle.InputSourceManual), "そろった：入力元");
            Assert.That(ownedYaw, Is.GreaterThan(0f), "そろった：照準");
            Assert.That(ownedFire, Is.EqualTo(1), "そろった：発射");
        }

        [UnityTest]
        public IEnumerator 有限でない照準の操作値では砲塔が動かずその後の正しい操作値で動く([Values(false, true)] bool byRate)
        {
            yield return Place(withPlayer: true);
            yield return Board();
            StopAdapters();
            WeaponUdon.SetProgramVariable(nameof(Weapon.aimByRate), byRate);

            // 量で回すときは、入力 0 で角度が変わらない。乗ってから入力アダプターを止めるまでに動いた分を戻しておく。
            WeaponUdon.SetProgramVariable(nameof(Weapon.yaw), 0f);
            WeaponUdon.SetProgramVariable(nameof(Weapon.pitch), 0f);
            UdonBehaviour control = Part(typeof(YakimaTankControlState));
            foreach (float broken in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                control.SetProgramVariable(nameof(YakimaTankControlState.turretYawInput), broken);
                control.SetProgramVariable(nameof(YakimaTankControlState.gunPitchInput), broken);
                yield return PhysicsSeconds(0.2f);
                Assert.That(Read<float>(WeaponUdon, nameof(Weapon.yaw)), Is.EqualTo(0f).Within(1e-3f), broken + "：左右");
                Assert.That(Read<float>(WeaponUdon, nameof(Weapon.pitch)), Is.EqualTo(0f).Within(1e-3f), broken + "：上下");
            }

            control.SetProgramVariable(nameof(YakimaTankControlState.turretYawInput), 0.5f);
            control.SetProgramVariable(nameof(YakimaTankControlState.gunPitchInput), 0f);
            yield return PhysicsSeconds(0.3f);
            Assert.That(Read<float>(WeaponUdon, nameof(Weapon.yaw)), Is.GreaterThan(1f), "正しい操作値に戻しても動かない");
        }
    }
}
