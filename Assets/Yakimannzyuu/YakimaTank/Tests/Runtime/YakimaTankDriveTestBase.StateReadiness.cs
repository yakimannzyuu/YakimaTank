using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using VRC.Udon.Common;
using Yakimannzyuu.YakimaTank.Editor;
using Life = Yakimannzyuu.YakimaTank.YakimaTankLife;
using Reset = Yakimannzyuu.YakimaTank.YakimaTankResetController;
using Sync = Yakimannzyuu.YakimaTank.YakimaTankVehicleSync;
using Weapon = Yakimannzyuu.YakimaTank.YakimaTankWeaponSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 状態の確定と、操作資格のための厳密な全車完了（#6 P1-1）。状態と R の入れ方は <see cref="PlaceWithReset"/> のある #7 の試験と同じ。
    /// ClientSim のローカルのプレイヤーはいつも最初の参加者なので、先に参加した人がいる端末の Start（HasEarlierPlayer）はここでは作れない。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        /// <summary>自分の車両と <see cref="_other"/> のほかに置いた車両。後処理で一緒に止める。</summary>
        private readonly List<GameObject> _extraVehicles = new List<GameObject>();

        private bool SettledForControl => CallReturning<bool>(_reset, nameof(Reset._IsAllSettledForControl));

        private int HoldReason => CallReturning<int>(_reset, nameof(Reset._GetControlHoldReason));

        private int ExactVehicles => CallReturning<int>(_reset, nameof(Reset._CountExactlyApplied));

        private bool RequestConfirmed => CallReturning<bool>(_reset, nameof(Reset._HasConfirmedRequest));

        private static bool Confirmed(UdonBehaviour region)
        {
            return CallReturning<bool>(region, nameof(Sync._HasConfirmedState));
        }

        /// <summary>
        /// 引数のある関数の入口は <see cref="RequestOn"/> と同じ。返す値の変数は、入口の名前にもう一度番号が付く。
        /// 引数の型は確かめない。受付の Udon が一度呼ぶと、変数の型が object に変わるため。
        /// </summary>
        private static bool AppliedExactly(UdonBehaviour region, int value)
        {
            const string param = "__0_exactRequest__param";
            const string entry = "__0_" + nameof(Sync._IsResetAppliedExactly);
            Assert.That(region.GetProgramVariableType(param), Is.Not.Null, "領域に " + param + " の変数がない");
            region.SetProgramVariable(param, value);
            return CallReturning<bool>(region, entry);
        }

        /// <summary>
        /// Start の前の複製の所有権を移し、通知も届ける。ClientSim は Start の前の OnOwnershipTransferred を捨てるので、
        /// 届く場合の動きは直接入れて確かめる。
        /// </summary>
        private void GiveBeforeStart(VRCPlayerApi player, GameObject root)
        {
            Session.SetOwner(player, root);
            Session.SetOwner(player, Regions(root)[2].gameObject);
            foreach (UdonBehaviour region in Regions(root))
            {
                NotifyOwnerBeforeStart(region, player);
            }
        }

        private static void NotifyOwnerBeforeStart(UdonBehaviour udon, VRCPlayerApi player)
        {
            Assert.That(udon.RunEventAdvanced("_onOwnershipTransferred", true, true, ("Player", player)), Is.True, "Start の前の通知が届かない（判定にならない）");
        }

        /// <summary>3 領域の基準の由来と、確定しているかが由来と合うことを、車体・Life・武器の順に比べる。</summary>
        private static void AssertBaselines(GameObject root, int vehicle, int life, int weapon, string message)
        {
            UdonBehaviour[] regions = Regions(root);
            int[] expected = { vehicle, life, weapon };
            Assert.That(regions.Select(r => CallReturning<int>(r, nameof(Sync._GetBaseline))), Is.EqualTo(expected), message + "（車体・Life・武器の基準の由来）");
            Assert.That(regions.Select(Confirmed), Is.EqualTo(expected.Select(Reset.IsBaselineConfirmed)), message + "（車体・Life・武器の確定）");
        }

        private static void AssertBaselines(GameObject root, int expected, string message)
        {
            AssertBaselines(root, expected, expected, expected, message);
        }

        private void AssertHeld(int reason, int exact, string message)
        {
            Assert.That(HoldReason, Is.EqualTo(reason), message + "（保留の理由）");
            Assert.That(SettledForControl, Is.False, message + "（操作を認めた）");
            Assert.That(ExactVehicles, Is.EqualTo(exact), message + "（ちょうど適用済みの台数）");
        }

        private void AssertSettled(int vehicles, string message)
        {
            Assert.That(HoldReason, Is.EqualTo(Reset.HoldNone), message + "（保留の理由）");
            Assert.That(SettledForControl, Is.True, message + "（操作を認めない）");
            Assert.That(ExactVehicles, Is.EqualTo(vehicles), message + "（ちょうど適用済みの台数）");
        }

        /// <summary>1 領域（車体・Life・武器の順の番号）だけに、有効な状態を入れる。vehicles は一覧の台数（Life の処理した命中の長さ）。</summary>
        private static void InjectRegion(GameObject root, int index, int sender, int applied, int vehicles = 2, int health = 100)
        {
            UdonBehaviour region = Regions(root)[index];
            float now = Time.realtimeSinceStartup;
            if (index == 0)
            {
                InjectInto(region, sender, Read<int>(region, nameof(Sync.epoch)), now, root.transform.position, root.transform.rotation, Vector3.zero, true, applied: applied);
            }
            else if (index == 1)
            {
                int[] none = Enumerable.Repeat(-1, vehicles).ToArray();
                InjectLife(region, now, health, Read<int>(region, nameof(Life.respawnGeneration)), none, none, applied);
            }
            else
            {
                InjectWeapon(region, now, 0f, 0f, true, 0, Vector3.zero, Vector3.zero, applied);
            }
        }

        /// <summary>受付の Update が、全車の適用を見届けるのを待つ。</summary>
        private static IEnumerator WaitSettle()
        {
            yield return null;
            yield return null;
        }

        [UnityTest]
        public IEnumerator 初代のオーナーは初期値から確定し乗車中や破壊中や車体と武器の所有の分割では全車完了を取り消さない()
        {
            yield return PlaceWithReset();
            AssertBaselines(_vehicleRoot, Reset.BaselineInitialOwner, "初代のオーナー");
            AssertBaselines(_other, Reset.BaselineInitialOwner, "初代のオーナー");
            Assert.That(RequestConfirmed, Is.True, "初代の受付の R が確定しない");
            AssertSettled(2, "初回の R=0");

            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 100f));
            yield return PhysicsSeconds(0.2f);
            yield return Board();
            yield return null;
            AssertSettled(2, "乗車中");

            DestroyByHits(1);
            yield return null;
            Assert.That(Read<int>(LifeUdon, nameof(Life.health)), Is.EqualTo(0), "破壊されていない（判定にならない）");
            Assert.That(CallReturning<bool>(LifeUdon, nameof(Life._IsDestroyed)), Is.True);
            Assert.That(Confirmed(LifeUdon), Is.True, "HP 0 を未確定にした");
            Assert.That(CallReturning<int>(LifeUdon, nameof(Life._GetMaxHealthPoints)), Is.EqualTo(100), "最大 HP");
            AssertSettled(2, "破壊・復活待ち中");

            Session.SetOwner(Session.SpawnRemotePlayer("A"), Regions(_other)[2].gameObject);
            yield return WaitSettle();
            AssertSettled(2, "車体と武器の所有の分割");
        }

        [UnityTest]
        public IEnumerator 状態を受けるまでは初期HPやR0がそろって見えても未確定で不正な状態でも確定せず有効なHP0の状態で確定する()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            GameObject clone = CloneBeforeStart(a);
            AssertBaselines(clone, Reset.BaselineUnknown, "Start の前");
            yield return StartClone();
            SpawnReset(SpawnRegistry(_vehicleRoot, clone));
            yield return PhysicsSeconds(0.5f);

            UdonBehaviour life = Regions(clone)[1];
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(100), "仮の最大 HP が入っていない（判定にならない）");
            Assert.That(RequestNumber, Is.EqualTo(0), "R は 0（判定にならない）");
            AssertBaselines(clone, Reset.BaselineUnknown, "状態を受けていない");
            AssertHeld(Reset.HoldUnknownState, 1, "R=0 でも状態を受けていない車両がある");

            // 番号だけが 0 にそろっても、由来がなければ確定にしない。
            foreach (UdonBehaviour region in Regions(clone))
            {
                region.SetProgramVariable(nameof(Sync.resetApplied), 0);
                region.SetProgramVariable(nameof(Sync.resetApplying), 0);
            }

            AssertHeld(Reset.HoldUnknownState, 1, "番号だけがそろった");

            float now = Time.realtimeSinceStartup;
            InjectApplied(clone, a.playerId, now, 0, format: 1);
            InjectApplied(clone, a.playerId, now + 0.01f, Reset.Unknown);
            AssertBaselines(clone, Reset.BaselineUnknown, "前の形式と未送信の既定値");
            InjectLife(life, now + 0.02f, 101, 0, new[] { -1, -1 }, new[] { -1, -1 });
            Assert.That(Confirmed(life), Is.False, "範囲の外の HP で確定した");
            Assert.That(CallReturning<bool>(life, nameof(Life._IsDestroyed)), Is.False, "未知の HP を破壊とみなした");

            InjectApplied(clone, a.playerId, now + 0.03f, 0, health: 0);
            AssertBaselines(clone, Reset.BaselineReceived, "有効な状態");
            Assert.That(CallReturning<bool>(life, nameof(Life._IsDestroyed)), Is.True, "受けた HP 0 が破壊にならない");
            Assert.That(Read<int>(life, nameof(Life.presentationRequests)), Is.EqualTo(1), "初回の受理で表示の初期化が 1 回でない");
            AssertSettled(2, "HP 0 の車両を含む全車の基準が確定した");

            // 確定した後の不正な状態は、確定も番号も変えない。
            InjectApplied(clone, a.playerId, now + 0.04f, Reset.Unknown);
            AssertBaselines(clone, Reset.BaselineReceived, "確定した後の不正な状態");
            AssertSettled(2, "確定した後の不正な状態");
        }

        [UnityTest]
        public IEnumerator Startの前に1領域だけ届いた状態はStartの後にその領域だけを確定し過去の発射やリセットを再演しない()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            for (int index = 0; index < RegionNames.Length; index++)
            {
                GameObject clone = CloneBeforeStart(a);
                _extraVehicles.Add(clone);
                UdonBehaviour effects = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(YakimaTankVehicleEffects));
                DestroyedProbe probe = DestroyedOf(clone);

                // 領域が適用済みの R=2 を、受付からも先に知る。
                foreach (UdonBehaviour region in Regions(clone))
                {
                    RequestOn(region, 2);
                }

                if (index == 2)
                {
                    // 過去の発射の番号と向きを持つ武器の状態。
                    InjectWeapon(Regions(clone)[2], Time.realtimeSinceStartup, 0f, 0f, false, 5, clone.transform.position, Vector3.forward, 2);
                }
                else
                {
                    InjectRegion(clone, index, a.playerId, 2, health: 0);
                }

                AssertBaselines(clone, Reset.BaselineUnknown, RegionNames[index] + "だけを Start の前に受けた");
                yield return StartClone();

                int[] expected = { Reset.BaselineUnknown, Reset.BaselineUnknown, Reset.BaselineUnknown };
                expected[index] = Reset.BaselineReceived;
                AssertBaselines(clone, expected[0], expected[1], expected[2], RegionNames[index] + "だけを Start の前に受けた後の Start");
                UdonBehaviour[] regions = Regions(clone);
                Assert.That(AppliedExactly(regions[index], 2), Is.True, RegionNames[index] + "が受けた番号を失った");
                AssertRegions(clone, nameof(Sync.resetStarts), 0, "過去のリセットを適用した");
                Assert.That(Read<int>(regions[2], nameof(Weapon.shownFires)), Is.EqualTo(0), "過去の発射を出した");
                if (index == 1)
                {
                    Assert.That(Read<int>(regions[1], nameof(Life.health)), Is.EqualTo(0), "受けた HP 0 を失った");
                    AssertDestroyedShown(probe, effects, true, 1, 0, 1, "受けた HP 0 では煙だけを出し、過去の撃破は出さない");
                }

                // 引き継いでも、適用済みと受けた領域だけは R=2 を始め直さない。
                yield return GiveVehicle(Networking.LocalPlayer, clone);
                int[] baselines = { Reset.BaselineUnverified, Reset.BaselineUnverified, Reset.BaselineUnverified };
                baselines[index] = Reset.BaselineInherited;
                AssertBaselines(clone, baselines[0], baselines[1], baselines[2], RegionNames[index] + "だけを受けて引き継いだ");
                int[] starts = { 1, 1, 1 };
                starts[index] = 0;
                AssertEach(clone, nameof(Sync.resetStarts), starts[0], starts[1], starts[2], RegionNames[index] + "だけを受けて引き継いだ");
            }
        }

        [UnityTest]
        public IEnumerator Startの前に今のオーナーでない人の車体の状態が届いても確定せずその人がオーナーになると確定する()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(a);
            InjectRegion(clone, 0, b.playerId, 0);
            yield return StartClone();
            AssertBaselines(clone, Reset.BaselineUnknown, "今のオーナーでない B の状態だけが届いた");

            yield return GiveVehicle(b, clone);
            AssertBaselines(clone, Reset.BaselineReceived, Reset.BaselineUnknown, Reset.BaselineUnknown, "保留した状態の B がオーナーになった");
        }

        [UnityTest]
        public IEnumerator 受付がStartの前に受けたRはStartの後に確定し所有権だけが来たRは未確認にする()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            GameObject registry = SpawnRegistry(_vehicleRoot, _other);

            yield return StartResetAfter(registry, a, () => InjectReset(0));
            Assert.That(Flag(_reset, nameof(Reset.isOwnerMode)), Is.False, "受付が A のものでない（判定にならない）");
            Assert.That(RequestConfirmed, Is.True, "Start の前に受けた R を失った");
            AssertSettled(2, "Start の前に R を受けた");

            yield return StartResetAfter(registry, a, () => GiveResetBeforeStart(Networking.LocalPlayer));
            Assert.That(RequestNumber, Is.EqualTo(0), "#7 の初期基準（判定にならない）");
            Assert.That(RequestConfirmed, Is.False, "所有権だけが来た受付の R を確定にした");
            AssertHeld(Reset.HoldUnverifiedOwner, 0, "Start の前に所有権だけが来た");

            yield return StartResetAfter(registry, a, () =>
            {
                InjectReset(0);
                GiveResetBeforeStart(Networking.LocalPlayer);
            });
            Assert.That(Flag(_reset, nameof(Reset.isOwnerMode)), Is.True, "受付のオーナーで始まっていない（判定にならない）");
            AssertSettled(2, "Start の前に R を受けてから所有権が来た");
        }

        /// <summary>受付を差し替え、owner のものにして beforeStart を済ませてから始める。</summary>
        private IEnumerator StartResetAfter(GameObject registry, VRCPlayerApi owner, System.Action beforeStart)
        {
            Object.Destroy(_reset.gameObject);
            yield return null;
            var holder = new GameObject("BeforeStart");
            holder.SetActive(false);
            _reset = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(ResetPrefabPath), holder.transform).GetComponent<UdonBehaviour>();
            foreach (UdonBehaviour behaviour in _reset.GetComponentsInChildren<UdonBehaviour>(true))
            {
                UdonManager.Instance.RegisterUdonBehaviour(behaviour);
            }

            _reset.SetProgramVariable(nameof(Reset.registry), registry.GetComponent<UdonBehaviour>());
            Session.SetOwner(owner, _reset.gameObject);
            beforeStart();
            Assert.That(RequestConfirmed, Is.False, "Start の前に確定した");
            _reset.transform.SetParent(null, true);
            Object.Destroy(holder);
            yield return PhysicsSeconds(0.2f);
        }

        private void GiveResetBeforeStart(VRCPlayerApi player)
        {
            Session.SetOwner(player, _reset.gameObject);
            NotifyOwnerBeforeStart(_reset, player);
        }

        [UnityTest]
        public IEnumerator 状態を受けずに所有権が来た領域は番号が0にそろっても次のリセットを適用しても未確認のままで有効な状態を受けると確定して引き継げる()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(a);
            yield return StartClone();
            SpawnReset(SpawnRegistry(_vehicleRoot, clone));
            yield return PhysicsSeconds(0.5f);

            yield return GiveVehicle(Networking.LocalPlayer, clone);
            Assert.That(Regions(clone).All(r => Flag(r, nameof(Sync.isOwnerMode))), Is.True, "所有権が来ていない（判定にならない）");
            AssertRegions(clone, nameof(Sync.resetApplied), 0, "#7 の初期基準（判定にならない）");
            Assert.That(AppliedVehicles, Is.EqualTo(2), "#7 の照合が変わった");
            AssertBaselines(clone, Reset.BaselineUnverified, "状態を受けずに所有権が来た");
            AssertHeld(Reset.HoldUnverifiedOwner, 1, "状態を受けずに所有権が来た");

            // #7 の復旧はそのまま動く。ただし、適用しただけでは確定にしない。
            InjectRequest(a.playerId, 0);
            yield return WaitSettle();
            AssertRegions(clone, nameof(Sync.resetApplied), 1, "#7 の適用が変わった");
            Assert.That(Read<int>(_reset, nameof(Reset.settledRequest)), Is.EqualTo(1), "#7 の見届けが変わった");
            AssertHeld(Reset.HoldUnverifiedOwner, 1, "未確認のまま適用した");

            yield return GiveVehicle(b, clone);
            AssertHeld(Reset.HoldUnverifiedOwner, 1, "未確認のまま所有権を渡した");
            InjectApplied(clone, b.playerId, Time.realtimeSinceStartup, 1);
            AssertBaselines(clone, Reset.BaselineReceived, "新しいオーナーの状態を受けた");
            AssertSettled(2, "新しいオーナーの状態を受けた");

            yield return GiveVehicle(Networking.LocalPlayer, clone);
            AssertBaselines(clone, Reset.BaselineInherited, "受けた状態から引き継いだ");
            AssertSettled(2, "受けた状態から引き継いだ");
        }

        /// <summary>
        /// 現オーナーの状態を正とする（2026-12-23 の決定）。状態を受けずにオーナーになった人は低い世代から始め得るので、受け手は世代の低さでは弾かない。
        /// 送った本人は、送信に成功して時間がたっても未確認のまま。
        /// </summary>
        [UnityTest]
        public IEnumerator 状態を受けずにオーナーになった人は送れても未確認のままで受け手はその人の低い世代の状態を確定として使い前のオーナーの状態へ戻さない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(a);
            yield return StartClone();
            SpawnReset(SpawnRegistry(_vehicleRoot, clone));
            yield return PhysicsSeconds(0.5f);
            UdonBehaviour[] regions = Regions(clone);
            int[] none = { -1, -1 };

            // 送る側：自分が状態を受けずにオーナーになった。
            yield return GiveVehicle(Networking.LocalPlayer, clone);
            foreach (UdonBehaviour region in regions)
            {
                region.OnPreSerialization();
                region.OnPostSerialization(new SerializationResult(true, 100));
            }

            Assert.That(Read<int>(regions[0], nameof(Sync.syncSender)), Is.EqualTo(LocalId), "未確認のオーナーが状態を送らない");
            yield return WaitRealtime(1f);
            AssertBaselines(clone, Reset.BaselineUnverified, "送信に成功して時間がたった");
            AssertHeld(Reset.HoldUnverifiedOwner, 1, "送信に成功して時間がたった");

            // 受ける側：A の状態の後に、状態を受けずにオーナーになった B の状態が届いた。
            yield return GiveVehicle(a, clone);
            float now = Time.realtimeSinceStartup;
            Vector3 position = clone.transform.position;
            InjectInto(regions[0], a.playerId, 8, now, position, Quaternion.identity, Vector3.zero, true);
            InjectLife(regions[1], now, 40, 5, none, none);
            InjectWeapon(regions[2], now, 30f, 0f, false, 6, position, Vector3.forward);
            Assert.That(Read<int>(regions[0], nameof(Sync.epoch)), Is.EqualTo(8), "A の状態を使わない（判定にならない）");

            // 車体は、所有権の移動より先に届いて保留になっても、低い世代を理由に捨てない。
            InjectInto(regions[0], b.playerId, 1, now + 0.1f, position, Quaternion.identity, Vector3.zero, true);
            Assert.That(Read<int>(regions[0], nameof(Sync.epoch)), Is.EqualTo(8), "オーナーになる前の B の状態を使った");
            yield return GiveVehicle(b, clone);
            InjectLife(regions[1], now + 0.1f, 100, 0, none, none);
            InjectWeapon(regions[2], now + 0.1f, 0f, 0f, true, 0, Vector3.zero, Vector3.zero);
            Assert.That(Read<int>(regions[0], nameof(Sync.epoch)), Is.EqualTo(1), "今のオーナーの車体の世代");
            Assert.That(Read<int>(regions[1], nameof(Life.respawnGeneration)), Is.EqualTo(0), "今のオーナーの復活の世代");
            Assert.That(Read<int>(regions[1], nameof(Life.health)), Is.EqualTo(100), "今のオーナーの HP");
            Assert.That(Flag(regions[2], nameof(Weapon.loaded)), Is.True, "今のオーナーの装填");
            AssertBaselines(clone, Reset.BaselineReceived, "未確認のオーナーの状態を受けた");
            yield return WaitSettle();
            AssertSettled(2, "未確認のオーナーの状態を受けた");

            // 前のオーナーの高い世代の標本が後から届いても、今のオーナーの状態を上書きしない。
            InjectInto(regions[0], a.playerId, 9, now + 0.2f, position, Quaternion.identity, Vector3.zero, true);
            Assert.That(Read<int>(regions[0], nameof(Sync.epoch)), Is.EqualTo(1), "前のオーナーの遅れた標本で上書きした");
            yield return GiveVehicle(Networking.LocalPlayer, clone);
            AssertBaselines(clone, Reset.BaselineInherited, "受けた状態から引き継いだ");
        }

        [UnityTest]
        public IEnumerator Startの前に所有権が移ってきたオーナーは初代とせず使った状態があるLifeだけを引き継ぎとする()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");

            GameObject silent = CloneBeforeStart(a);
            _extraVehicles.Add(silent);
            GiveBeforeStart(Networking.LocalPlayer, silent);
            yield return StartClone();
            AssertBaselines(silent, Reset.BaselineUnverified, "状態は届かず、Start の前に所有権だけが来た");

            // 車体と武器は、Start でオーナーなら Start の前に届いた状態を捨てる（仕様書 0.6.2）。Life は届いた状態を使う。
            GameObject received = CloneBeforeStart(a);
            InjectApplied(received, a.playerId, Time.realtimeSinceStartup, 0);
            GiveBeforeStart(Networking.LocalPlayer, received);
            yield return StartClone();
            AssertBaselines(received, Reset.BaselineUnverified, Reset.BaselineInherited, Reset.BaselineUnverified, "Start の前に状態と所有権が来た");
            _extraVehicles.Add(received);

            // 使えない状態でも、ほかの人が先にいた形跡になる。所有権の通知は届けない。
            GameObject invalid = CloneBeforeStart(a);
            InjectApplied(invalid, a.playerId, Time.realtimeSinceStartup, Reset.Unknown);
            Session.SetOwner(Networking.LocalPlayer, invalid);
            Session.SetOwner(Networking.LocalPlayer, Regions(invalid)[2].gameObject);
            yield return StartClone();
            AssertBaselines(invalid, Reset.BaselineUnverified, "Start の前に使えない状態だけが届き、通知なしで所有権が来た");
        }

        [UnityTest]
        public IEnumerator 受付はRを受けるまで未確定で受けずに引き継いだオーナーも確定とせず有効なRを受けて確定する()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(30f, 0f, 0f), _vehicleRoot.transform.rotation);
            SpawnReset(SpawnRegistry(_vehicleRoot, _other));
            Session.SetOwner(a, _reset.gameObject);
            yield return PhysicsSeconds(0.5f);
            Assert.That(Flag(_reset, nameof(Reset.isOwnerMode)), Is.False, "受付が A のものでない（判定にならない）");
            Assert.That(RequestConfirmed, Is.False);
            AssertHeld(Reset.HoldUnknownRequest, 0, "R を受けていない");

            InjectReset(0, format: 2);
            InjectReset(Reset.Unknown);
            AssertHeld(Reset.HoldUnknownRequest, 0, "不正な R");

            yield return GiveReset(Networking.LocalPlayer);
            Assert.That(RequestNumber, Is.EqualTo(0), "#7 の初期基準（判定にならない）");
            Assert.That(RequestConfirmed, Is.False, "R を受けずに引き継いだ受付の R を確定にした");
            AssertHeld(Reset.HoldUnverifiedOwner, 0, "R を受けずに引き継いだ");

            yield return GiveReset(a);
            InjectReset(0);
            Assert.That(RequestConfirmed, Is.True, "有効な R で確定しない");
            AssertSettled(2, "有効な R を受けた");
            yield return GiveReset(Networking.LocalPlayer);
            AssertSettled(2, "受けた R を引き継いだ");
        }

        [UnityTest]
        public IEnumerator 登録した全車を対象にし最後の1台の1領域だけが未完なら全車完了にしない([Values(2, 6, 7)] int count)
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            var vehicles = new List<GameObject> { _vehicleRoot };
            for (int index = 1; index < count; index++)
            {
                GameObject vehicle = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(25f * index, 0f, 0f), _vehicleRoot.transform.rotation);
                vehicles.Add(vehicle);
                _extraVehicles.Add(vehicle);
            }

            SpawnReset(SpawnRegistry(vehicles.ToArray()));
            yield return PhysicsSeconds(0.5f);
            AssertSettled(count, "初回の R=0");

            GameObject last = vehicles[count - 1];
            Session.SetOwner(a, Regions(last)[2].gameObject);
            yield return WaitSettle();
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "R が進まない（判定にならない）");
            yield return WaitSettle();
            AssertHeld(Reset.HoldResetInProgress, count - 1, "最後の 1 台の武器だけ未完");

            InjectRegion(last, 2, a.playerId, 1, count);
            yield return WaitSettle();
            AssertSettled(count, "最後の 1 台も終えた");
        }

        [UnityTest]
        public IEnumerator 車体とLifeと武器のどの1領域が遅れても全車完了にせず3領域がそろって完了にする()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _other);
            for (int late = 0; late < RegionNames.Length; late++)
            {
                int request = late + 1;
                InjectRequest(a.playerId, late);
                Assert.That(RequestNumber, Is.EqualTo(request), "R が進まない（判定にならない）");
                for (int index = 0; index < RegionNames.Length; index++)
                {
                    if (index != late)
                    {
                        InjectRegion(_other, index, a.playerId, request);
                    }
                }

                yield return WaitSettle();
                AssertHeld(Reset.HoldResetInProgress, 1, RegionNames[late] + "だけ未完");
                Assert.That(AppliedExactly(Regions(_other)[late], request), Is.False, RegionNames[late] + "を適用済みにした");

                // 領域はそろったが、この端末の受付がまだ見届けていない。
                InjectRegion(_other, late, a.playerId, request);
                Assert.That(Read<int>(_reset, nameof(Reset.settledRequest)), Is.EqualTo(late), "もう見届けた（判定にならない）");
                AssertHeld(Reset.HoldResetInProgress, 2, RegionNames[late] + "も終えたが見届ける前");
                yield return WaitSettle();
                AssertSettled(2, RegionNames[late] + "も終えた");
            }
        }

        [UnityTest]
        public IEnumerator 見届けた後に次のRを適用した領域が先に届くと既存の完了は保ったまま操作を保留し次のRで全車がそろうと解く()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _other);
            for (int early = 0; early < RegionNames.Length; early++)
            {
                int request = early + 1;
                InjectRequest(a.playerId, early);
                InjectApplied(_other, a.playerId, Time.realtimeSinceStartup, request);
                yield return WaitSettle();
                AssertSettled(2, "R=" + request);

                InjectRegion(_other, early, a.playerId, request + 1);
                yield return WaitSettle();
                Assert.That(RequestNumber, Is.EqualTo(request), "R はまだ届いていない（判定にならない）");
                Assert.That(Read<int>(_reset, nameof(Reset.settledRequest)), Is.EqualTo(request), "見届けた R が変わった");
                Assert.That(AppliedVehicles, Is.EqualTo(2), "#7 の「以上」の照合が変わった");
                AssertHeld(Reset.HoldNewerRegion, 1, RegionNames[early] + "だけ次の R が先に届いた");

                UdonBehaviour region = Regions(_other)[early];
                Assert.That(new[] { request, request + 1, request + 2 }.Select(r => AppliedExactly(region, r)), Is.EqualTo(new[] { false, true, false }),
                    RegionNames[early] + "の番号の完全一致（R・R＋1・R＋2）");

                // 受付が領域の番号から次の R を引き継ぐ（#7 の復旧）。残りの領域がそろうまで保留する。
                InjectRequest(a.playerId, early);
                Assert.That(RequestNumber, Is.EqualTo(request + 1), "受付が先に届いた番号を引き継がない");
                yield return WaitSettle();
                AssertHeld(Reset.HoldResetInProgress, 1, "次の R の残りの領域が未完");
                for (int index = 0; index < RegionNames.Length; index++)
                {
                    InjectRegion(_other, index, a.playerId, request + 1);
                }

                yield return WaitSettle();
                AssertSettled(2, "次の R で全車がそろった");
            }
        }

        /// <summary>採番・見届け・送る要求・世代・適用の開始・所有の値。判定の前後で比べる。</summary>
        private string Observed()
        {
            var values = new List<object>();
            foreach (string field in new[]
                     {
                         nameof(Reset.request), nameof(Reset.settledRequest), nameof(Reset.pendingBase), nameof(Reset.heldBase), nameof(Reset.acceptedRequests),
                         nameof(Reset.sentRequests), nameof(Reset.requestedCount),
                     })
            {
                values.Add(field + "=" + _reset.GetProgramVariable(field));
            }

            foreach (GameObject root in new[] { _vehicleRoot, _other })
            {
                foreach (string field in new[]
                         {
                             nameof(Sync.requestedCount), nameof(Sync.resetRequest), nameof(Sync.resetApplied), nameof(Sync.resetApplying), nameof(Sync.resetStarts),
                             nameof(Sync.isOwnerMode),
                         })
                {
                    values.Add(field + "=" + string.Join("/", Regions(root).Select(r => r.GetProgramVariable(field))));
                }

                UdonBehaviour[] regions = Regions(root);
                values.Add("epoch=" + regions[0].GetProgramVariable(nameof(Sync.epoch)));
                values.Add("generation=" + regions[1].GetProgramVariable(nameof(Life.respawnGeneration)));
                values.Add("owner=" + OwnerId(root) + "/" + OwnerId(regions[2].gameObject));
            }

            return string.Join(" ", values);
        }

        private void AskRepeatedly(string message)
        {
            string before = Observed();
            for (int count = 0; count < 20; count++)
            {
                _ = SettledForControl;
                _ = HoldReason;
                _ = ExactVehicles;
                _ = RequestConfirmed;
                foreach (UdonBehaviour region in Regions(_other))
                {
                    Confirmed(region);
                    AppliedExactly(region, RequestNumber + 1);
                }
            }

            Assert.That(Observed(), Is.EqualTo(before), message + "：判定を続けて呼んだら値が変わった");
        }

        [UnityTest]
        public IEnumerator 判定を続けて呼んでも採番と世代と送る要求と適用の開始と所有は変わらない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            AskRepeatedly("完了");

            yield return GiveVehicle(a, _other);
            InjectRequest(a.playerId, 0);
            yield return WaitSettle();
            AssertHeld(Reset.HoldResetInProgress, 1, "未完（判定にならない）");
            AskRepeatedly("リセット中");

            InjectApplied(_other, a.playerId, Time.realtimeSinceStartup, 2);
            AssertHeld(Reset.HoldNewerRegion, 1, "次の R が先に届いた（判定にならない）");
            AskRepeatedly("次の R が先に届いた");
        }
    }
}
