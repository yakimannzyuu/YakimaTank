using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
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
    /// 全車両リセットの受付・適用済みの番号・引継ぎ（#7 SPEC §3・§5 の RST-REQ／RST-OWN／RST-JOIN の PlayMode）。
    /// ClientSim はオーナー宛てのイベントをいつも自分で実行し、送った人も自分になるので、受付が受ける要求は <see cref="YakimaTankResetController._AcceptRequest"/> に、
    /// 受ける R は <see cref="YakimaTankResetController._AcceptState"/> に、各領域の状態はそれぞれの _AcceptState に直接入れる。
    /// 3 領域とも、適用を始めた呼出しの中で初期化を終えて適用済みにする（Life と車体は R3、武器は R4）。完了していない領域は、その領域をほかの人のものにして、
    /// その人の状態が届くまでで作る。自分の車両は一覧の 0 番、相手は 1 番。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private UdonBehaviour _reset;

        private int RequestNumber => Read<int>(_reset, nameof(Reset.request));

        private int AppliedVehicles => CallReturning<int>(_reset, nameof(Reset._CountApplied));

        /// <summary>
        /// 自分の車両と相手の車両、2 台の一覧、その一覧を参照する受付を置く。全部ローカルのプレイヤーのもの。
        /// 相手は自分の車両から offset の所（既定は横へ 30 m。撃つ試験は前に置く）。
        /// </summary>
        private IEnumerator PlaceWithReset(Vector3? offset = null)
        {
            yield return Place(withPlayer: true);
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + (offset ?? new Vector3(30f, 0f, 0f)), _vehicleRoot.transform.rotation);
            SpawnReset(SpawnRegistry(_vehicleRoot, _other));
            yield return PhysicsSeconds(0.5f);
            Assert.That(Flag(_reset, nameof(Reset.isOwnerMode)), Is.True, "受付のオーナーで始まっていない（判定にならない）");
            Assert.That(RequestNumber, Is.EqualTo(0), "受付のオーナーが初期基準の 0 から始めていない（判定にならない）");
            Assert.That(CallReturning<bool>(_reset, nameof(Reset._TargetsReady)), Is.True, "一覧の 2 台に 3 領域がそろっていない（判定にならない）");
        }

        /// <summary>一覧を参照する受付を置く。置いた端末（ローカルのプレイヤー）がオーナー。</summary>
        private void SpawnReset(GameObject registry)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ResetPrefabPath);
            Assert.That(prefab, Is.Not.Null, "受付の Prefab がない");
            _reset = YakimaTankPlayTuning.Spawn(prefab, Vector3.zero, Quaternion.identity).GetComponent<UdonBehaviour>();
            _reset.SetProgramVariable(nameof(Reset.registry), registry.GetComponent<UdonBehaviour>());
        }

        /// <summary>車体の同期・生存の状態・武器の同期の順。</summary>
        private static UdonBehaviour[] Regions(GameObject root)
        {
            return new[]
            {
                YakimaTankRuntimeValues.FindBehaviour(root, typeof(Sync)),
                YakimaTankRuntimeValues.FindBehaviour(root, typeof(Life)),
                YakimaTankRuntimeValues.FindBehaviour(root, typeof(Weapon)),
            };
        }

        private static readonly string[] RegionNames = { "車体", "Life", "武器" };

        /// <summary>車両のルート（車体・Life）と子の武器の所有権を渡す。武器は別の所有権の領域。</summary>
        private IEnumerator GiveVehicle(VRCPlayerApi player, GameObject root)
        {
            Session.SetOwner(player, root);
            Session.SetOwner(player, YakimaTankRuntimeValues.FindBehaviour(root, typeof(Weapon)).gameObject);
            yield return null;
            yield return null;
        }

        private IEnumerator GiveReset(VRCPlayerApi player)
        {
            Session.SetOwner(player, _reset.gameObject);
            yield return null;
            yield return null;
        }

        private void InjectRequest(int player, int baseRequest)
        {
            _reset.SetProgramVariable(nameof(Reset.incomingRequestPlayer), player);
            _reset.SetProgramVariable(nameof(Reset.incomingRequestBase), baseRequest);
            _reset.SendCustomEvent(nameof(Reset._AcceptRequest));
        }

        private void InjectReset(int value, byte format = Reset.SyncFormat)
        {
            _reset.SetProgramVariable(nameof(Reset.syncFormat), format);
            _reset.SetProgramVariable(nameof(Reset.syncRequest), value);
            _reset.SendCustomEvent(nameof(Reset._AcceptState));
        }

        /// <summary>
        /// 3 領域へ、同じ送った人・時刻・適用済みの番号の状態を入れる（一覧が 2 台なので、Life の処理した命中は 2 台分）。
        /// 車体は今の位置に止まった状態、武器は正面・装填済み、Life は世代 0。
        /// 形式は領域ごとに別の番号（車体は形式3、Life と武器は形式2）なので、format を省けば各領域の今の形式を入れる。
        /// format を渡すと 3 領域に同じ番号を入れる（どの領域にとっても古い形式を試すとき）。
        /// </summary>
        private static void InjectApplied(GameObject root, int sender, float sendTime, int applied, byte? format = null, int health = 100, bool loaded = true,
            Vector3? position = null)
        {
            UdonBehaviour[] regions = Regions(root);
            InjectInto(regions[0], sender, Read<int>(regions[0], nameof(Sync.epoch)), sendTime, position ?? root.transform.position, root.transform.rotation, Vector3.zero, true,
                applied: applied, format: format ?? Sync.SyncFormat);
            InjectLife(regions[1], sendTime, health, 0, new[] { -1, -1 }, new[] { -1, -1 }, applied, format ?? Life.SyncFormat);
            InjectWeapon(regions[2], sendTime, 0f, 0f, loaded, 0, Vector3.zero, Vector3.zero, applied, format ?? Weapon.SyncFormat);
        }

        /// <summary>
        /// 受付が配る R の入口（引数つき）を試験から呼ぶ。UdonSharp は、引数のある関数の入口を「__0_関数の名前」に、引数を「__0_引数の名前__param」の変数に置く
        /// （<see cref="PressDesktopFire"/> と同じ）。変数がなければ、名前が変わったことが分かる。
        /// </summary>
        private static void RequestOn(UdonBehaviour region, int value)
        {
            const string entry = "__0_" + nameof(Sync._OnResetRequested);
            const string param = "__0_requestValue__param";
            Assert.That(region.GetProgramVariableType(param), Is.EqualTo(typeof(int)), "領域に " + param + " の変数がない");
            region.SetProgramVariable(param, value);
            region.SendCustomEvent(entry);
        }

        /// <summary>初期化を終えたときの入口。3 領域とも適用を始めた呼出しの中で通すので、試験から呼ぶのは、権限のない領域が書かないことの確かめだけ。</summary>
        private static void Complete(params UdonBehaviour[] regions)
        {
            foreach (UdonBehaviour region in regions)
            {
                region.SendCustomEvent(nameof(Sync._CompleteReset));
            }
        }

        private static void AssertRegions(GameObject root, string field, int expected, string message)
        {
            UdonBehaviour[] regions = Regions(root);
            string observed = string.Join("・", regions.Select((r, i) => RegionNames[i] + "=" + r.GetProgramVariable(field)));
            for (int index = 0; index < regions.Length; index++)
            {
                Assert.That(Read<int>(regions[index], field), Is.EqualTo(expected), $"{message}（{RegionNames[index]}の {field}。{observed}）");
            }
        }

        private static int[] Counts(GameObject root, string field)
        {
            return Regions(root).Select(r => Read<int>(r, field)).ToArray();
        }

        /// <summary>3 領域の値を、車体・Life・武器の順に比べる。</summary>
        private static void AssertEach(GameObject root, string field, int vehicle, int life, int weapon, string message)
        {
            Assert.That(Counts(root, field), Is.EqualTo(new[] { vehicle, life, weapon }), $"{message}（車体・Life・武器の {field}）");
        }

        private static IEnumerator WaitRealtime(float seconds)
        {
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < seconds)
            {
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator 全車リセット後の出し直しで発射番号を保ち次の全車リセットも完了する()
        {
            yield return PlaceWithReset();
            Assert.That(CallReturning<bool>(_reset, nameof(Reset._RequestReset)), Is.True);
            Assert.That(RequestNumber, Is.EqualTo(1));
            Assert.That(AppliedVehicles, Is.EqualTo(2));
            UdonBehaviour weapon = Regions(_vehicleRoot)[2];
            weapon.SetProgramVariable(nameof(Weapon.fireNumber), 4);
            weapon.SetProgramVariable(nameof(Weapon.lastOwnFire), 7);
            yield return HandOverBeforeDestroy(Session.SpawnRemotePlayer("A"));

            _vehicleRoot = YakimaTankPlayTuning.Respawn(_vehicleRoot, _prefab, Working(_ => { }));
            _vehicle = YakimaTankRuntimeValues.FindVehicle(_vehicleRoot);
            yield return PhysicsSeconds(0.5f);

            AssertRegions(_vehicleRoot, nameof(Sync.resetRequest), 1, "前の要求番号");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "前の適用済み番号");
            weapon = Regions(_vehicleRoot)[2];
            Assert.That(Read<int>(weapon, nameof(Weapon.fireNumber)), Is.EqualTo(4));
            Assert.That(Read<int>(weapon, nameof(Weapon.lastOwnFire)), Is.EqualTo(7));
            Assert.That(CallReturning<bool>(_reset, nameof(Reset._RequestReset)), Is.True);
            Assert.That(RequestNumber, Is.EqualTo(2));
            Assert.That(AppliedVehicles, Is.EqualTo(2));
            yield return WaitSettle();
            AssertSettled(2, "出し直した車両を含む次の全車リセット");
        }

        [UnityTest]
        public IEnumerator 同じ基準の2つの要求は1件にまとまり3領域が全車で適用を終えるまで完了に数えず終えた後の別の押下で2件目になる()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");

            // 相手の車両の武器だけを A のものにする。受けた番号 0 のまま、A の状態が届くまで未完の領域になる。
            UdonBehaviour[] own = Regions(_vehicleRoot);
            UdonBehaviour[] other = Regions(_other);
            Session.SetOwner(a, other[2].gameObject);
            yield return null;
            yield return null;

            InjectRequest(a.playerId, 0);
            InjectRequest(b.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "同じ基準 0 の 2 つの要求で R が 1 つだけ進まない");
            Assert.That(Read<int>(_reset, nameof(Reset.acceptedRequests)), Is.EqualTo(1), "受理した数");
            Assert.That(Read<int>(_reset, nameof(Reset.mergedRequests)), Is.EqualTo(1), "合流した数");

            // 自分がオーナーの 5 領域に配られ、適用を 1 回ずつ始めて、同じ呼出しの中で初期化を終えて適用済みにする。A の武器は始めない。
            AssertRegions(_vehicleRoot, nameof(Sync.resetRequest), 1, "R が配られない");
            AssertRegions(_other, nameof(Sync.resetRequest), 1, "R が配られない");
            AssertRegions(_vehicleRoot, nameof(Sync.resetStarts), 1, "適用を 1 回だけ始めていない");
            AssertEach(_other, nameof(Sync.resetStarts), 1, 1, 0, "オーナーの領域だけが 1 回だけ適用を始めていない");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "初期化を終えて適用済みにしない");
            AssertEach(_other, nameof(Sync.resetApplied), 1, 1, 0, "オーナーの領域が適用済みにしないか、A の武器が適用済みになった");
            Assert.That(AppliedVehicles, Is.EqualTo(1), "武器だけ未完の 2 台目を完了に数えた");
            Assert.That(CallReturning<bool>(_reset, nameof(Reset._RequestReset)), Is.False, "1 領域が未完のまま次の押下を送った");
            Assert.That(RequestNumber, Is.EqualTo(1), "未完のまま R が進んだ");

            // 適用済みの番号は、その領域の状態と同じ送信で送る。
            own[0].OnPreSerialization();
            own[1].OnPreSerialization();
            own[2].OnPreSerialization();
            AssertRegions(_vehicleRoot, nameof(Sync.syncResetApplied), 1, "送る状態に適用済みの番号が載らない");

            // A が武器の初期化を終えて送った。
            InjectWeapon(other[2], Time.realtimeSinceStartup, 0f, 0f, true, 0, Vector3.zero, Vector3.zero, 1);
            Assert.That(AppliedVehicles, Is.EqualTo(2), "全車の 3 領域が終えたのに完了に数えない");
            Assert.That(CallReturning<bool>(_reset, nameof(Reset._RequestReset)), Is.True, "完了後の押下を送らない");
            Assert.That(RequestNumber, Is.EqualTo(2), "完了後の別の押下で R が 2 にならない");
            Assert.That(Read<int>(_reset, nameof(Reset.acceptedRequests)), Is.EqualTo(2), "完了後の別の押下が 2 件目にならない");
            Assert.That(Read<int>(_reset, nameof(Reset.pendingBase)), Is.EqualTo(Reset.Unknown), "受理された押下が残っている");
            AssertEach(_other, nameof(Sync.resetStarts), 2, 2, 0, "2 件目の R で、オーナーの領域が適用を 1 回ずつ始めない");
            Assert.That(AppliedVehicles, Is.EqualTo(1), "A の武器が 2 件目の R を適用する前に、2 台目を完了に数えた");
        }

        [UnityTest]
        public IEnumerator 前のRが全車で完了する前に届いた同じ基準の要求は待たせ完了を見届けてから1件だけ進める()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");

            // 相手の車両の武器を A のものにして、A の状態が届くまで前の R を未完にする。
            UdonBehaviour otherWeapon = Regions(_other)[2];
            Session.SetOwner(a, otherWeapon.gameObject);
            yield return null;
            yield return null;
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "1 件目を受理しない（判定にならない）");

            // 押した人の画面では完了していたが、受付の画面ではまだ完了していない要求（受付の見え方が遅れている）。
            InjectRequest(a.playerId, 1);
            InjectRequest(b.playerId, 1);
            Assert.That(Read<int>(_reset, nameof(Reset.lastRequestResult)), Is.EqualTo(Reset.RequestHold), "前の R が未完の要求を待たせない");
            Assert.That(Read<int>(_reset, nameof(Reset.heldRequests)), Is.EqualTo(1), "同じ基準の 2 つを 1 つにまとめて待たせない");
            yield return WaitRealtime(Reset.HeldRecheckInterval + 0.3f);
            Assert.That(RequestNumber, Is.EqualTo(1), "未完のまま待たせた要求で R が進んだ");

            // A が武器の初期化を終えて送った。
            InjectWeapon(otherWeapon, Time.realtimeSinceStartup, 0f, 0f, true, 0, Vector3.zero, Vector3.zero, 1);
            float deadline = Time.realtimeSinceStartup + 3f;
            while (RequestNumber < 2 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(RequestNumber, Is.EqualTo(2), "完了を見届けても待たせた要求で R が進まない");
            yield return WaitRealtime(Reset.HeldRecheckInterval + 0.3f);
            Assert.That(RequestNumber, Is.EqualTo(2), "待たせた 2 つの要求で R が 2 回進んだ");
            Assert.That(Read<int>(_reset, nameof(Reset.acceptedRequests)), Is.EqualTo(2), "受理した数");
            Assert.That(Read<int>(_reset, nameof(Reset.heldBase)), Is.EqualTo(Reset.Unknown), "待たせた要求が残っている");
        }

        [UnityTest]
        public IEnumerator 受付のオーナーは状態を受けていない領域が残る間はRが0でも要求を待たせ番号がそろうと1件だけ進める()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            GameObject clone = CloneBeforeStart(a);
            yield return StartClone();
            SpawnReset(SpawnRegistry(_vehicleRoot, clone));
            yield return PhysicsSeconds(0.5f);
            Assert.That(Flag(_reset, nameof(Reset.isOwnerMode)), Is.True, "受付のオーナーで始まっていない（判定にならない）");
            AssertRegions(clone, nameof(Sync.resetApplied), Reset.Unknown, "A の車両の状態をまだ受けていない（判定にならない）");

            // 受付を引き継いだ直後など、R も領域の番号もそろっていない画面に、古い基準 0 の要求が届いた。
            InjectRequest(a.playerId, 0);
            Assert.That(Read<int>(_reset, nameof(Reset.lastRequestResult)), Is.EqualTo(Reset.RequestHold), "番号がそろう前に R=0 を完了とみなした");
            yield return WaitRealtime(Reset.HeldRecheckInterval + 0.3f);
            Assert.That(RequestNumber, Is.EqualTo(0), "番号がそろう前に R が進んだ");

            InjectApplied(clone, a.playerId, Time.realtimeSinceStartup, 0);
            float deadline = Time.realtimeSinceStartup + 3f;
            while (RequestNumber < 1 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(RequestNumber, Is.EqualTo(1), "番号がそろっても待たせた要求で R が進まない");
            Assert.That(Read<int>(_reset, nameof(Reset.acceptedRequests)), Is.EqualTo(1), "受理した数");
        }

        [UnityTest]
        public IEnumerator 受付の所有者が受理の前に代わると押した端末が同じ基準で送り直し1件だけ受理され遅れて届いた送り直しは合流する()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            yield return GiveReset(a);
            Assert.That(Flag(_reset, nameof(Reset.isOwnerMode)), Is.False, "受付が A に移っていない（判定にならない）");

            Assert.That(CallReturning<bool>(_reset, nameof(Reset._RequestReset)), Is.True, "R が 0 で対象がそろっているのに押せない");
            yield return null;
            yield return null;
            Assert.That(RequestNumber, Is.EqualTo(0), "受付のオーナーでない端末が R を進めた");
            Assert.That(Read<int>(_reset, nameof(Reset.pendingBase)), Is.EqualTo(0), "押した基準を覚えていない");
            Assert.That(Read<int>(_reset, nameof(Reset.sentRequests)), Is.EqualTo(1), "送った数");

            // A が受理の前に退出して B へ移った。押した端末は同じ基準 0 で送り直す。
            yield return GiveReset(b);
            Assert.That(Read<int>(_reset, nameof(Reset.sentRequests)), Is.EqualTo(2), "受付が代わっても送り直さない");
            Assert.That(RequestNumber, Is.EqualTo(0), "受理されていないのに R が進んだ");

            // B も受理の前に退出して、押した端末自身がオーナーになった。
            yield return GiveReset(Networking.LocalPlayer);
            Assert.That(RequestNumber, Is.EqualTo(1), "送り直した要求を受理しない");
            Assert.That(Read<int>(_reset, nameof(Reset.acceptedRequests)), Is.EqualTo(1), "受理した数");
            Assert.That(Read<int>(_reset, nameof(Reset.sentRequests)), Is.EqualTo(3), "送った数");
            Assert.That(Read<int>(_reset, nameof(Reset.pendingBase)), Is.EqualTo(Reset.Unknown), "受理された押下が残っている");
            AssertRegions(_vehicleRoot, nameof(Sync.resetRequest), 1, "新しいオーナーが R を配らない");

            // 前の受付に向けた送り直しが遅れて届いても、同じ基準 0 なので合流する。
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "遅れて届いた送り直しで R が 2 回進んだ");
            Assert.That(Read<int>(_reset, nameof(Reset.lastRequestResult)), Is.EqualTo(Reset.RequestMerged), "遅れて届いた送り直しを合流しない");
        }

        [UnityTest]
        public IEnumerator Rが先に届いた領域はオーナーになるまで適用を始めず所有権が来ると1回だけ始め同じRや既に適用したRでは始めない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _other);
            yield return GiveReset(a);
            InjectApplied(_other, a.playerId, Time.realtimeSinceStartup, 0);

            InjectReset(1);
            Assert.That(RequestNumber, Is.EqualTo(1), "受付の R を受けない（判定にならない）");
            AssertRegions(_other, nameof(Sync.resetRequest), 1, "オーナーでない領域が R を覚えていない");
            AssertRegions(_other, nameof(Sync.resetStarts), 0, "オーナーでない領域が適用を始めた");
            AssertRegions(_vehicleRoot, nameof(Sync.resetStarts), 1, "自分がオーナーの領域が適用を始めない");

            // A が適用済みを送る前に退出して、受けた番号 0 のまま所有権が来た（状態の送信前の引継ぎ）。
            yield return GiveVehicle(Networking.LocalPlayer, _other);
            AssertRegions(_other, nameof(Sync.resetStarts), 1, "所有権が来ても、受けた番号 0 から R=1 の適用を始めない");
            AssertRegions(_other, nameof(Sync.resetApplied), 1, "所有権が来て始めた適用で、初期化を終えて適用済みにしない");

            InjectReset(1);
            AssertRegions(_other, nameof(Sync.resetStarts), 1, "既に適用した同じ R をもう一度受けて、初期化をもう一度始めた");
            yield return WaitSettle();
            AssertBaselines(_other, Reset.BaselineInherited, "受けた状態から引き継いで適用した");
            AssertSettled(2, "途中退出の引き継ぎの後");
        }

        [UnityTest]
        public IEnumerator 状態が先に届いた領域は適用済みの番号を保ち後から届いたRで完了に数え所有権が来ても適用し直さず同じ番号を送る()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _vehicleRoot);
            yield return GiveVehicle(a, _other);
            yield return GiveReset(a);

            float now = Time.realtimeSinceStartup;
            InjectApplied(_vehicleRoot, a.playerId, now, 1);
            InjectApplied(_other, a.playerId, now, 1);
            Assert.That(RequestNumber, Is.EqualTo(0), "R はまだ届いていない（判定にならない）");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "R より先に届いた適用済みの番号を保たない");
            AssertRegions(_other, nameof(Sync.resetApplied), 1, "R より先に届いた適用済みの番号を保たない");

            InjectReset(1);
            Assert.That(AppliedVehicles, Is.EqualTo(2), "後から届いた R で、先に届いた適用済みの番号を完了に数えない");

            // A が適用済みを送った後に退出して、所有権が来た（状態の送信後の引継ぎ）。
            yield return GiveVehicle(Networking.LocalPlayer, _vehicleRoot);
            AssertRegions(_vehicleRoot, nameof(Sync.resetStarts), 0, "受けた状態で適用済みの R を、所有権が来て適用し直した");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "受けた適用済みの番号を引き継がない");
            UdonBehaviour[] own = Regions(_vehicleRoot);
            own[0].OnPreSerialization();
            own[1].OnPreSerialization();
            own[2].OnPreSerialization();
            AssertRegions(_vehicleRoot, nameof(Sync.syncResetApplied), 1, "引き継いだ番号を状態と一組で送らない");
        }

        [UnityTest]
        public IEnumerator 適用済みを送る前に所有権を失った旧オーナーは遅れて初期化を終えても適用済みを書かず送る要求もしない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            InjectRequest(b.playerId, 0);
            AssertRegions(_vehicleRoot, nameof(Sync.resetStarts), 1, "適用を始めない（判定にならない）");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "初期化を終えて適用済みにしない（判定にならない）");

            // 3 領域とも適用を始めた呼出しの中で終える。所有権を失った後に終えたときの入口が呼ばれても、権限があった間の番号を変えず、送る要求もしない。
            yield return GiveVehicle(b, _vehicleRoot);
            UdonBehaviour life = Regions(_vehicleRoot)[1];
            int lifeRequests = Read<int>(life, nameof(Life.requestedCount));
            Complete(Regions(_vehicleRoot));
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "権限を失った後の入口で、権限があった間に終えた番号が変わった");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplying), 1, "権限を失った領域の始めた適用が、適用済みの番号とそろわない");
            Assert.That(Read<int>(life, nameof(Life.requestedCount)), Is.EqualTo(lifeRequests), "権限を失った Life が送る要求をした");

            // 所有権の通知が届く前（オーナーの印と始めた適用が残っている間）に初期化を終えても、実際のオーナーでなければ書かない。
            // 始めた適用は、どの領域でも適用済みより新しい R=2 にする。
            foreach (UdonBehaviour region in Regions(_vehicleRoot))
            {
                region.SetProgramVariable(nameof(Sync.isOwnerMode), true);
                region.SetProgramVariable(nameof(Sync.resetApplying), 2);
            }

            Complete(Regions(_vehicleRoot));
            int[] applied = Counts(_vehicleRoot, nameof(Sync.resetApplied));
            int requests = Read<int>(life, nameof(Life.requestedCount));

            // 作ったオーナーの印は、次のフレームの Update で送る側の処理に入らないように戻してから判定する。
            foreach (UdonBehaviour region in Regions(_vehicleRoot))
            {
                region.SetProgramVariable(nameof(Sync.isOwnerMode), false);
            }

            Assert.That(applied, Is.EqualTo(new[] { 1, 1, 1 }), "所有権の通知の前に、実際のオーナーでない領域が適用済みを書いた（車体・Life・武器）");
            Assert.That(requests, Is.EqualTo(lifeRequests), "所有権の通知の前に、実際のオーナーでない Life が送る要求をした");
        }

        [UnityTest]
        public IEnumerator 所有権が移った後に前のオーナーの古い番号の状態が後から届いても使わず保留にもせず新しい結果を保つ()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            yield return GiveVehicle(a, _other);
            float now = Time.realtimeSinceStartup;
            InjectApplied(_other, a.playerId, now, 0);

            yield return GiveVehicle(b, _other);
            Vector3 kept = _other.transform.position;
            InjectApplied(_other, b.playerId, now + 0.1f, 1);
            AssertRegions(_other, nameof(Sync.resetApplied), 1, "新しいオーナーの適用済みの番号を使わない（判定にならない）");
            int[] rejected = Counts(_other, nameof(Sync.rejectedCount));

            // A が退出の直前に送った状態が、B の状態より後に届いた（送った時刻も新しい）。
            Vector3 late = kept + new Vector3(5f, 0f, 5f);
            InjectApplied(_other, a.playerId, now + 0.2f, 0, health: 40, loaded: false, position: late);
            int[] after = Counts(_other, nameof(Sync.rejectedCount));
            for (int index = 0; index < after.Length; index++)
            {
                Assert.That(after[index], Is.EqualTo(rejected[index] + 1), RegionNames[index] + "が古い番号の状態を弾かない");
            }

            AssertRegions(_other, nameof(Sync.resetApplied), 1, "古い番号の状態で適用済みの番号が戻った");
            UdonBehaviour[] regions = Regions(_other);
            Assert.That(Read<int>(regions[1], nameof(Life.health)), Is.EqualTo(100), "古い番号の状態の HP を使った");
            Assert.That(Flag(regions[2], nameof(Weapon.loaded)), Is.True, "古い番号の状態の装填を使った");

            // 保留にしていれば、A へ所有権が戻ったときにその位置へ置かれる。
            yield return GiveVehicle(a, _other);
            Assert.That(Vector3.Distance(_other.transform.position, late), Is.GreaterThan(1f), "古い番号の状態を保留にして、所有権が戻ったときに使った");
        }

        [UnityTest]
        public IEnumerator 前の形式と未送信の既定値と負や受理済みより古い番号の状態は使わず受付のRも戻さない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _other);
            yield return GiveReset(a);
            float now = Time.realtimeSinceStartup;
            int[] rejected = Counts(_other, nameof(Sync.rejectedCount));

            InjectApplied(_other, a.playerId, now, 0, format: 1);
            InjectApplied(_other, a.playerId, now + 0.1f, Reset.Unknown);
            InjectApplied(_other, a.playerId, now + 0.2f, -5);
            int[] after = Counts(_other, nameof(Sync.rejectedCount));
            for (int index = 0; index < after.Length; index++)
            {
                Assert.That(after[index], Is.EqualTo(rejected[index] + 3), RegionNames[index] + "が前の形式・未送信の既定値・負の番号の状態を弾かない");
            }

            AssertRegions(_other, nameof(Sync.resetApplied), 0, "弾いた状態で適用済みの番号が変わった");
            InjectApplied(_other, a.playerId, now + 0.3f, 2);
            AssertRegions(_other, nameof(Sync.resetApplied), 2, "正しい状態を使わない（判定にならない）");
            InjectApplied(_other, a.playerId, now + 0.4f, 1);
            AssertRegions(_other, nameof(Sync.resetApplied), 2, "受理済みより古い番号の状態で戻った");

            int controllerRejected = Read<int>(_reset, nameof(Reset.rejectedCount));
            InjectReset(3);
            InjectReset(2);
            InjectReset(Reset.Unknown);
            InjectReset(4, format: 2);
            Assert.That(RequestNumber, Is.EqualTo(3), "受付の R が戻ったか、不正な R を使った");
            Assert.That(Read<int>(_reset, nameof(Reset.rejectedCount)), Is.EqualTo(controllerRejected + 3), "戻った R・未送信の既定値・形式違いを弾かない");
        }

        [UnityTest]
        public IEnumerator Startの前に届いた適用済みの番号とRはStartの後に使い新しい番号の後で古い番号の状態が届いても新しい番号を保つ()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour[] regions = Regions(clone);
            float now = Time.realtimeSinceStartup;

            InjectInto(regions[0], other.playerId, StoppedEpoch, now, StoppedPosition, StoppedRotation, Vector3.zero, true, applied: 2);
            InjectLife(regions[1], now, 100, 0, new int[0], new int[0], 2);
            InjectWeapon(regions[2], now, 10f, 0f, true, 0, Vector3.zero, Vector3.zero, 2);
            InjectInto(regions[0], other.playerId, StoppedEpoch + 1, now + 0.1f, StoppedPosition + new Vector3(-20f, 0f, 0f), Quaternion.identity, Vector3.zero, true, applied: 1);
            InjectLife(regions[1], now + 0.1f, 50, 0, new int[0], new int[0], 1);
            InjectWeapon(regions[2], now + 0.1f, -20f, 0f, false, 0, Vector3.zero, Vector3.zero, 1);
            foreach (UdonBehaviour region in regions)
            {
                RequestOn(region, 3);
            }

            AssertRegions(clone, nameof(Sync.resetStarts), 0, "Start の前に適用を始めた");
            yield return StartClone();
            AssertRegions(clone, nameof(Sync.resetApplied), 2, "Start の前に届いた新しい番号を使わないか、古い番号で戻った");
            AssertRegions(clone, nameof(Sync.resetRequest), 3, "Start の前に届いた R を覚えていない");
            AssertRegions(clone, nameof(Sync.resetStarts), 0, "オーナーでない領域が適用を始めた");
            Assert.That(Read<int>(regions[0], nameof(Sync.epoch)), Is.EqualTo(StoppedEpoch), "古い番号の車体の状態を使った");
            Assert.That(Read<int>(regions[1], nameof(Life.health)), Is.EqualTo(100), "古い番号の生存の状態を使った");
            Assert.That(Flag(regions[2], nameof(Weapon.loaded)), Is.True, "古い番号の武器の状態を使った");

            // 途中参加した端末が後からオーナーになると、引き継いだ番号 2 から R=3 を 1 回だけ始める。
            yield return GiveVehicle(Networking.LocalPlayer, clone);
            AssertRegions(clone, nameof(Sync.resetStarts), 1, "後からオーナーになった途中参加の端末が、未適用の R を始めない");
            AssertRegions(clone, nameof(Sync.resetApplied), 3, "後からオーナーになった途中参加の端末が、初期化を終えて R=3 を適用済みにしない");
        }

        [UnityTest]
        public IEnumerator Startの前に届いたRは自分がオーナーでもStartの後に1回だけ適用を始める()
        {
            yield return Place(withPlayer: true);
            GameObject clone = CloneBeforeStart(Networking.LocalPlayer);
            UdonBehaviour[] regions = Regions(clone);
            foreach (UdonBehaviour region in regions)
            {
                RequestOn(region, 1);
            }

            AssertRegions(clone, nameof(Sync.resetStarts), 0, "Start の前に適用を始めた");
            yield return StartClone();
            AssertRegions(clone, nameof(Sync.resetApplied), 1, "初代のオーナーが初期基準の 0 から R=1 を適用しない");
            AssertRegions(clone, nameof(Sync.resetStarts), 1, "Start の後に 1 回だけ適用を始めない");
        }

        [UnityTest]
        public IEnumerator 送った時刻が有限でない状態は3領域とも使わずその後の正しい状態を使える()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            yield return GiveVehicle(b, _vehicleRoot);
            float[] broken = { float.NaN, float.PositiveInfinity, float.NegativeInfinity };
            float now = Time.realtimeSinceStartup;
            Vector3 kept = _vehicleRoot.transform.position;
            InjectApplied(_vehicleRoot, b.playerId, now, 0, health: 60, loaded: false);
            int[] rejected = Counts(_vehicleRoot, nameof(Sync.rejectedCount));
            foreach (float time in broken)
            {
                InjectApplied(_vehicleRoot, b.playerId, time, 1, health: 90, position: kept + new Vector3(20f, 0f, 0f));
            }

            yield return null;
            Assert.That(Counts(_vehicleRoot, nameof(Sync.rejectedCount)), Is.EqualTo(rejected.Select(r => r + broken.Length)), "有限でない時刻を弾かない（車体・Life・武器）");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 0, "弾いた状態の番号を使った");
            AssertBaselines(_vehicleRoot, Reset.BaselineReceived, "弾いた状態で確定が変わった");
            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, kept), Is.LessThan(1e-3f), "弾いた状態の位置に置いた");
            Assert.That(Health, Is.EqualTo(60), "弾いた状態の HP を使った");
            Assert.That(Flag(WeaponUdon, nameof(Weapon.loaded)), Is.False, "弾いた状態の装填を使った");

            InjectApplied(_vehicleRoot, b.playerId, now + 0.1f, 0, health: 50);
            Assert.That(Counts(_vehicleRoot, nameof(Sync.rejectedCount)), Is.EqualTo(rejected.Select(r => r + broken.Length)), "有限でない時刻の後の正しい状態を弾いた（車体・Life・武器）");
            Assert.That(Health, Is.EqualTo(50));

            // Start の前でも同じ。先に壊れた時刻が届いても、後の正しい状態を落とさない。
            GameObject clone = CloneBeforeStart(b);
            foreach (float time in broken)
            {
                InjectApplied(clone, b.playerId, time, 1, health: 90);
            }

            InjectApplied(clone, b.playerId, now + 0.1f, 0, health: 40, loaded: false);
            yield return StartClone();
            AssertBaselines(clone, Reset.BaselineReceived, "Start の前の正しい状態");
            AssertRegions(clone, nameof(Sync.resetApplied), 0, "Start の前の壊れた時刻の状態を使った");
            Assert.That(Read<int>(Regions(clone)[1], nameof(Life.health)), Is.EqualTo(40));
            Assert.That(Flag(Regions(clone)[2], nameof(Weapon.loaded)), Is.False);
        }

        [UnityTest]
        public IEnumerator 所有権の通知が届く前でも実際のオーナーでない領域は同期変数を書かず送る要求もしない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            yield return GiveVehicle(b, _vehicleRoot);
            InjectApplied(_vehicleRoot, b.playerId, Time.realtimeSinceStartup, 0, health: 40, loaded: false);
            UdonBehaviour[] regions = Regions(_vehicleRoot);
            int epoch = Epoch;
            int[] requests = Counts(_vehicleRoot, nameof(Sync.requestedCount));

            // 所有権を失った通知がまだ届かず、オーナーの印と、送るはずだった値が残っている。
            foreach (UdonBehaviour region in regions)
            {
                region.SetProgramVariable(nameof(Sync.isOwnerMode), true);
            }

            regions[0].SetProgramVariable(nameof(Sync.epoch), epoch + 5);
            regions[1].SetProgramVariable(nameof(Life.health), 90);
            regions[2].SetProgramVariable(nameof(Weapon.yaw), 40f);
            SetInput(1f, 0f, 0f);
            foreach (UdonBehaviour region in regions)
            {
                region.OnPreSerialization();
            }

            regions[1].SendCustomEvent(nameof(Life._RetrySend));
            yield return WaitRealtime(0.3f);
            int[] after = Counts(_vehicleRoot, nameof(Sync.requestedCount));

            // 作ったオーナーの印は、判定の前に戻す。
            SetInput(0f, 0f, 0f);
            foreach (UdonBehaviour region in regions)
            {
                region.SetProgramVariable(nameof(Sync.isOwnerMode), false);
            }

            Assert.That(Read<int>(regions[0], nameof(Sync.syncSender)), Is.EqualTo(b.playerId), "車体の送った人を書いた");
            Assert.That(Read<int>(regions[0], nameof(Sync.syncEpoch)), Is.EqualTo(epoch), "車体の世代を書いた");
            Assert.That(Read<int>(regions[1], nameof(Life.syncHealth)), Is.EqualTo(40), "Life の HP を書いた");
            Assert.That(Read<float>(regions[2], nameof(Weapon.syncYaw)), Is.EqualTo(0f), "武器の角度を書いた");
            Assert.That(after, Is.EqualTo(requests), "送る要求をした（車体・Life・武器）");
        }

        [UnityTest]
        public IEnumerator 所有権の通知が届く前でも実際のオーナーでない受付はRを書かず送る要求もしない()
        {
            yield return PlaceWithReset();
            yield return GiveReset(Session.SpawnRemotePlayer("A"));
            InjectReset(3);
            int requests = Read<int>(_reset, nameof(Reset.requestedCount));

            // 所有権を失った通知がまだ届かず、オーナーの印と、送るはずだった R が残っている。
            _reset.SetProgramVariable(nameof(Reset.isOwnerMode), true);
            _reset.SetProgramVariable(nameof(Reset.request), 4);
            _reset.OnPreSerialization();
            _reset.SendCustomEvent(nameof(Reset._RetrySend));
            int sent = Read<int>(_reset, nameof(Reset.syncRequest));
            int after = Read<int>(_reset, nameof(Reset.requestedCount));
            _reset.SetProgramVariable(nameof(Reset.isOwnerMode), false);
            _reset.SetProgramVariable(nameof(Reset.request), 3);

            Assert.That(sent, Is.EqualTo(3), "受付の R を書いた");
            Assert.That(after, Is.EqualTo(requests), "送る要求をした");

            // 自分が実際のオーナーなら、同じ入口で書いて送る。
            yield return GiveReset(Networking.LocalPlayer);
            requests = Read<int>(_reset, nameof(Reset.requestedCount));
            _reset.SetProgramVariable(nameof(Reset.syncRequest), Reset.Unknown);
            _reset.OnPreSerialization();
            _reset.SendCustomEvent(nameof(Reset._RetrySend));
            Assert.That(Read<int>(_reset, nameof(Reset.syncRequest)), Is.EqualTo(3));
            Assert.That(Read<int>(_reset, nameof(Reset.requestedCount)), Is.EqualTo(requests + 1));
        }

        // ---- Life・車体の確定（R3。SPEC §4 の②③⑤・§5。RST-LIFE／RST-POSE／RST-RACE／FX-RST-01） ----

        [UnityTest]
        public IEnumerator 走行中で被弾した健在の車両は手動の1件で開始姿勢へ戻り速度と入力が0で最大HPになり世代と車体の初期化は1回ずつで適用済みの番号を同じ送信で送る()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            var spawn = Read<Vector3>(_vehicle, nameof(YakimaTankVehicle.spawnPosition));
            var spawnRotation = Read<Quaternion>(_vehicle, nameof(YakimaTankVehicle.spawnRotation));
            InjectHit(LifeUdon, LocalId, ShooterIndex, 1, 0);
            Assert.That(Health, Is.EqualTo(75), "被弾していない（判定にならない）");
            SetInput(1f, 0.5f, 0f);
            yield return PhysicsSeconds(2f);
            Assert.That(Vector3.Distance(Body.position, spawn), Is.GreaterThan(0.3f), "走っていない（判定にならない）");
            Assert.That(Body.velocity.magnitude, Is.GreaterThan(0.1f), "動いていない（判定にならない）");

            int generation = RespawnGeneration;
            int vehicleGeneration = Read<int>(_vehicle, nameof(YakimaTankVehicle.generation));
            int epoch = Epoch;
            int lifeRequests = Read<int>(LifeUdon, nameof(Life.requestedCount));
            int presentations = Read<int>(LifeUdon, nameof(Life.presentationRequests));

            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "手動の要求を受理しない（判定にならない）");

            // 物理の更新を待たずに、要求を受けた呼出しの中で確定している。
            Assert.That(Health, Is.EqualTo(100), "最大 HP に戻らない");
            Assert.That(RespawnGeneration, Is.EqualTo(generation + 1), "手動の 1 件で世代がちょうど 1 つ進まない");
            Assert.That(Read<float>(LifeUdon, nameof(Life.respawnTimer)), Is.EqualTo(0f), "復活の待ち時間が 0 に戻らない");
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.generation)), Is.EqualTo(vehicleGeneration + 1), "車体の初期化が 1 回でない（Life と車体の同期の二重のワープ）");
            Assert.That(Epoch, Is.EqualTo(epoch + 1), "車体の世代が 1 つ進まない（ほかの人の画面で補間せずに置かれない）");
            Assert.That(Vector3.Distance(Body.position, spawn), Is.LessThan(0.01f), "開始の位置に戻らない");
            Assert.That(Quaternion.Angle(Body.rotation, spawnRotation), Is.LessThan(0.1f), "開始の向きに戻らない");
            Assert.That(Body.velocity.magnitude, Is.LessThan(0.01f), "速度が残っている");
            Assert.That(Body.angularVelocity.magnitude, Is.LessThan(0.01f), "角速度が残っている");
            foreach (string input in new[]
                     {
                         nameof(YakimaTankVehicle.throttleInput), nameof(YakimaTankVehicle.steerInput), nameof(YakimaTankVehicle.brakeInput),
                         nameof(YakimaTankVehicle.turnRate),
                     })
            {
                Assert.That(Read<float>(_vehicle, input), Is.EqualTo(0f), input + " が残っている");
            }

            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "3 領域が初期化を終えて適用済みにしない");
            Assert.That(Read<int>(LifeUdon, nameof(Life.requestedCount)), Is.EqualTo(lifeRequests + 1), "Life の確定で送る要求が 1 回でない");
            AssertPresentation(LifeUdon, presentations + 1, generation + 1, "確定した新しい世代");

            // 適用済みの番号は、Life は HP・世代と、車体は開始姿勢・新しい世代と同じ送信に載る。
            SyncUdon.OnPreSerialization();
            LifeUdon.OnPreSerialization();
            Assert.That(Read<int>(SyncUdon, nameof(Sync.syncResetApplied)), Is.EqualTo(1), "車体の送る状態に適用済みの番号が載らない");
            Assert.That(Read<int>(SyncUdon, nameof(Sync.syncEpoch)), Is.EqualTo(epoch + 1), "車体の送る状態の世代");
            Assert.That(Vector3.Distance(Read<Vector3>(SyncUdon, nameof(Sync.syncPosition)), spawn), Is.LessThan(0.01f), "車体の送る状態の位置");
            Assert.That(Read<int>(LifeUdon, nameof(Life.syncResetApplied)), Is.EqualTo(1), "Life の送る状態に適用済みの番号が載らない");
            Assert.That(Read<int>(LifeUdon, nameof(Life.syncHealth)), Is.EqualTo(100), "Life の送る状態の HP");
            Assert.That(Read<int>(LifeUdon, nameof(Life.syncRespawnGeneration)), Is.EqualTo(generation + 1), "Life の送る状態の世代");

            // 同じ世代で表示の入口をもう一度通しても求めず、HP・世代・送る要求も変えない（表示経由の送信 0）。
            CallResetPresentation(LifeUdon, _vehicleRoot);
            AssertPresentation(LifeUdon, presentations + 1, generation + 1, "同じ世代の表示の入口");
        }

        [UnityTest]
        public IEnumerator 破壊されて復活の直前に手動の1件を受けると最大HPで世代が1つ進み予定していた通常の復活は起きず車体の初期化も1回だけ()
        {
            yield return PlaceWithReset();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 2f));
            yield return PhysicsSeconds(0.2f);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            DestroyByHits(1);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Read<float>(LifeUdon, nameof(Life.respawnTimer)) < 1.5f && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(RespawnGeneration, Is.EqualTo(0), "手動の前に通常の復活が起きた（判定にならない）");
            Assert.That(Read<float>(LifeUdon, nameof(Life.respawnTimer)), Is.GreaterThanOrEqualTo(1.5f), "復活の直前まで待てていない（判定にならない）");
            int vehicleGeneration = Read<int>(_vehicle, nameof(YakimaTankVehicle.generation));

            InjectRequest(a.playerId, 0);
            Assert.That(Health, Is.EqualTo(100), "破壊中に手動の要求を受けて最大 HP に戻らない");
            Assert.That(RespawnGeneration, Is.EqualTo(1), "手動の 1 件で世代がちょうど 1 つ進まない");
            Assert.That(Read<float>(LifeUdon, nameof(Life.respawnTimer)), Is.EqualTo(0f), "前の復活の待ち時間が残っている");

            // 前の待ち時間の期限（あと 0.5 秒ほど）を十分に過ぎても、通常の復活を上乗せしない。
            yield return PhysicsSeconds(1.5f);
            Assert.That(RespawnGeneration, Is.EqualTo(1), "前の待ち時間で通常の復活が重なった");
            Assert.That(Health, Is.EqualTo(100));
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.generation)), Is.EqualTo(vehicleGeneration + 1), "車体の初期化が 1 回でない");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "3 領域が適用済みにしない");
        }

        [UnityTest]
        public IEnumerator 命中で破壊された後の手動は最大HPに戻し手動の後に届いた前の世代宛ての命中と処理済みの命中は使わず新しい世代の新しい弾はHPだけを減らす()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");

            // 命中が先：破壊されてから手動の要求を受理した。
            DestroyByHits(1);
            InjectRequest(a.playerId, 0);
            Assert.That(Health, Is.EqualTo(100), "破壊の後の手動で最大 HP に戻らない");
            Assert.That(RespawnGeneration, Is.EqualTo(1), "世代が 1 つ進まない");

            // 手動が先：前の世代 0 を見て撃った申告は、手動の後に届いても使わない。
            InjectHit(LifeUdon, LocalId, ShooterIndex, 5, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitOldGeneration), "手動の前の世代に対する申告を使った");
            Assert.That(Health, Is.EqualTo(100));

            // 処理した命中はリセットしても残す（SPEC §3）。
            InjectHit(LifeUdon, LocalId, ShooterIndex, 4, 1);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitDuplicate), "リセットの前に処理した命中を数え直した");

            // 新しい世代の新しい弾は通常どおり使う。HP だけの更新では表示の初期化を求めない。
            int presentations = Read<int>(LifeUdon, nameof(Life.presentationRequests));
            InjectHit(LifeUdon, LocalId, ShooterIndex, 6, 1);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitUse), "新しい世代の新しい弾を使わない");
            Assert.That(Health, Is.EqualTo(75));
            AssertPresentation(LifeUdon, presentations, 1, "HP だけの更新");
        }

        [UnityTest]
        public IEnumerator 手動の後に走り直した車両は同じRの再送や送れなかったときの照合で初期化し直さず開始姿勢へ巻き戻らない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            InjectRequest(a.playerId, 0);
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "手動の 1 件を適用しない（判定にならない）");
            var spawn = Read<Vector3>(_vehicle, nameof(YakimaTankVehicle.spawnPosition));
            int generation = RespawnGeneration;
            int vehicleGeneration = Read<int>(_vehicle, nameof(YakimaTankVehicle.generation));
            int[] starts = Counts(_vehicleRoot, nameof(Sync.resetStarts));
            int rearms = Read<int>(WeaponUdon, nameof(Weapon.rearms));

            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(2f);
            Assert.That(Vector3.Distance(Body.position, spawn), Is.GreaterThan(0.3f), "走り直していない（判定にならない）");

            // 遅れて届いた同じ基準の要求は合流し、受付の同じ R をもう一度受けて配られても、送れなかった状態の送り直しで照合し直しても、始め直さない。
            // 受付の R は、オーナーでない端末が受けたときに、同じ値でも各領域へ配り直す。
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "遅れて届いた同じ基準の要求で R が進んだ");
            yield return GiveReset(a);
            InjectReset(1);
            InjectReset(1);
            Assert.That(RequestNumber, Is.EqualTo(1), "同じ R を受けて R が変わった（判定にならない）");

            SyncUdon.OnPostSerialization(new SerializationResult(false, 0));
            LifeUdon.OnPostSerialization(new SerializationResult(false, 0));
            WeaponUdon.OnPostSerialization(new SerializationResult(false, 0));
            yield return WaitRealtime(Life.RetryDelay + 0.3f);

            Assert.That(Counts(_vehicleRoot, nameof(Sync.resetStarts)), Is.EqualTo(starts), "同じ R で適用をもう一度始めた（車体・Life・武器）");
            Assert.That(RespawnGeneration, Is.EqualTo(generation), "同じ R で世代がもう一度進んだ");
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.generation)), Is.EqualTo(vehicleGeneration), "同じ R で車体をもう一度初期化した");
            Assert.That(Read<int>(WeaponUdon, nameof(Weapon.rearms)), Is.EqualTo(rearms), "同じ R で武器の角度・装填をもう一度戻した");
            Assert.That(Vector3.Distance(Body.position, spawn), Is.GreaterThan(0.3f), "走り直した車両が開始姿勢へ巻き戻った");
            AssertRegions(_vehicleRoot, nameof(Sync.resetApplied), 1, "適用済みの番号が変わった");
        }

        [UnityTest]
        public IEnumerator 車体を開始姿勢に置けない間は車体の適用済みの番号を進めず置けるようになった後の照合で1回だけ適用する()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            var spawn = Read<Vector3>(_vehicle, nameof(YakimaTankVehicle.spawnPosition));
            LogAssert.Expect(LogType.Error, new Regex(@"\[YakimaTank\].*mass"));
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.mass = 0f));
            Assert.That(Flag(_vehicle, nameof(YakimaTankVehicle.isReady)), Is.False, "設定が不正になっていない（判定にならない）");
            int epoch = Epoch;

            LogAssert.Expect(LogType.Error, new Regex(@"\[YakimaTank\].*mass"));
            InjectRequest(a.playerId, 0);
            AssertEach(_vehicleRoot, nameof(Sync.resetApplied), 0, 1, 1, "置けなかった車体を適用済みにしたか、Life と武器が適用しない");
            Assert.That(Read<int>(SyncUdon, nameof(Sync.resetApplying)), Is.EqualTo(0), "置けなかった車体が始めた適用を手放さない");
            Assert.That(Epoch, Is.EqualTo(epoch), "置けなかった車体の世代が進んだ");

            // 設定を直して入れ直すだけでは、要求を適用したことにしない。
            YakimaTankPlayTuning.Reapply(_vehicle, Working(_ => { }));
            Assert.That(Flag(_vehicle, nameof(YakimaTankVehicle.isReady)), Is.True, "設定が直っていない（判定にならない）");
            Assert.That(Read<int>(SyncUdon, nameof(Sync.resetApplied)), Is.EqualTo(0), "設定の入れ直しで適用済みにした");
            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(1f);
            Assert.That(Vector3.Distance(Body.position, spawn), Is.GreaterThan(0.1f), "走っていない（判定にならない）");

            // 送れなかった状態の送り直しで照合し直すと、始め直して開始姿勢へ 1 回だけ戻し、適用済みにする。
            int vehicleGeneration = Read<int>(_vehicle, nameof(YakimaTankVehicle.generation));
            SyncUdon.OnPostSerialization(new SerializationResult(false, 0));
            Assert.That(Read<int>(SyncUdon, nameof(Sync.resetApplied)), Is.EqualTo(1), "置けるようになった後の照合で適用しない");
            Assert.That(Vector3.Distance(Body.position, spawn), Is.LessThan(0.01f), "置けるようになった後の照合で開始の位置へ戻さない");
            SyncUdon.OnPostSerialization(new SerializationResult(false, 0));
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.generation)), Is.EqualTo(vehicleGeneration + 1), "車体の初期化が 1 回でない");
        }

        [UnityTest]
        public IEnumerator Startの前に2つのRを知ったオーナーはStartで1回だけ初期化し表示の初期化は最新の世代の1件だけ求めて表示先がなければ残す()
        {
            yield return Place(withPlayer: true);
            UdonBehaviour life = CloneLifeWithoutEffects(Networking.LocalPlayer);
            foreach (UdonBehaviour region in Regions(_other))
            {
                RequestOn(region, 1);
                RequestOn(region, 2);
            }

            AssertRegions(_other, nameof(Sync.resetStarts), 0, "Start の前に適用を始めた");
            AssertPresentation(life, 0, 0, "Start の前（準備前）");

            yield return StartClone();
            AssertRegions(_other, nameof(Sync.resetStarts), 1, "Start の後に 1 回だけ適用を始めない");
            AssertRegions(_other, nameof(Sync.resetApplied), 2, "3 領域が 2 つの R を 1 回の初期化で適用しない");
            Assert.That(Read<int>(life, nameof(Life.respawnGeneration)), Is.EqualTo(1), "Start の前に知った 2 つの R で、世代が 1 つだけ進まない");
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(100));
            AssertPresentation(life, 1, 1, "Start の後は、適用後の最新の世代の 1 件だけ");
            Assert.That(Flag(life, nameof(Life.presentationPending)), Is.True, "表示先がないのに、初期化を渡し済みにした");

            // Life と武器の Start の順によらず、武器の角度・装填は自分の R で 1 回だけ戻す（Life の世代の通知では戻さない）。
            Assert.That(Read<int>(Regions(_other)[2], nameof(Weapon.rearms)), Is.EqualTo(1), "Start の後に武器の角度・装填を戻したのが 1 回でない");
        }

        // ---- 武器・座席・旧弾（R4。SPEC §4 の④⑤・§5・§6。RST-WPN／RST-HIT／RST-RACE） ----

        /// <summary>
        /// Desktop の入力に、前進（W）と射撃のボタンの状態を渡す（<see cref="PressDesktopFire"/> と同じ入口。ほかのキーと視点は渡さない）。
        /// 入力元が止まっている間は、Update と同じく何も書かない。
        /// </summary>
        private static void PressDesktop(UdonBehaviour desktop, bool forward, bool fire)
        {
            if (!Flag(desktop, nameof(YakimaTankDesktopInput.isActive)))
            {
                return;
            }

            const string param = "__0_forward__param";
            Assert.That(desktop.GetProgramVariableType(param), Is.EqualTo(typeof(bool)), "Desktop の入力に " + param + " の変数がない");
            desktop.SetProgramVariable(param, forward);
            PressDesktopFire(desktop, fire);
        }

        /// <summary>座っていない武器の左右の角度と装填を直接入れる（座っていなければ Update は角度を変えない。装填の時間は既定の 3 秒）。</summary>
        private static void Aim(UdonBehaviour weapon, float yaw, bool loaded)
        {
            weapon.SetProgramVariable(nameof(Weapon.yaw), yaw);
            weapon.SetProgramVariable(nameof(Weapon.loaded), loaded);
            weapon.SetProgramVariable(nameof(Weapon.reloadTimer), 0f);
        }

        private static int OwnerId(GameObject target)
        {
            VRCPlayerApi owner = Networking.GetOwner(target);
            return owner == null ? YakimaTankSeat.NoPlayer : owner.playerId;
        }

        private static IEnumerator WaitFor(System.Func<bool> done, float seconds)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!done() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
        }

        /// <summary>飛んでいる見た目の弾（命中を数えない）の、撃ったときの R。</summary>
        private static int[] DisplayShellResets(GameObject root)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditor.UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankShell))
                .Where(b => Flag(b, nameof(YakimaTankShell.active)) && !Flag(b, nameof(YakimaTankShell.counting)))
                .Select(b => Read<int>(b, nameof(YakimaTankShell.resetNumber)))
                .ToArray();
        }

        [UnityTest]
        public IEnumerator 手動の1件で武器のオーナーは装填中を装填済みにし砲塔と砲身を初期の角度へ戻し前の発射の向きを消して発射の番号は残し適用済みの番号を同じ送信で送る()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            UdonBehaviour weapon = WeaponUdon;

            // 座っていないので、入れた角度と装填中は Update で変わらない。
            Aim(weapon, 40f, false);
            weapon.SetProgramVariable(nameof(Weapon.pitch), 10f);
            weapon.SetProgramVariable(nameof(Weapon.reloadTimer), 1f);
            weapon.SetProgramVariable(nameof(Weapon.fireNumber), 3);
            weapon.SetProgramVariable(nameof(Weapon.lastOwnFire), 3);
            weapon.SetProgramVariable(nameof(Weapon.firePosition), _vehicleRoot.transform.position + Vector3.up);
            weapon.SetProgramVariable(nameof(Weapon.fireDirection), _vehicleRoot.transform.forward);
            yield return null;
            Assert.That(TurretYaw(_vehicleRoot, weapon), Is.EqualTo(40f).Within(0.5f), "砲塔が回っていない（判定にならない）");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.False, "装填中でない（判定にならない）");
            int rearms = Read<int>(weapon, nameof(Weapon.rearms));
            int requested = Read<int>(weapon, nameof(Weapon.requestedCount));

            InjectRequest(a.playerId, 0);

            // 要求を受けた呼出しの中で戻して適用済みにする。同じ車両の Life の世代の通知では、もう一度戻さない。
            float pitchMin = Read<float>(weapon, nameof(Weapon.gunPitchMin));
            float pitchMax = Read<float>(weapon, nameof(Weapon.gunPitchMax));
            Assert.That(RespawnGeneration, Is.EqualTo(1), "Life の世代が進んでいない（判定にならない）");
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(0f), "左右の角度が 0 に戻らない");
            Assert.That(Read<float>(weapon, nameof(Weapon.pitch)), Is.EqualTo(Mathf.Clamp(0f, pitchMin, pitchMax)), "上下の角度が初期値に戻らない");
            Assert.That(TurretYaw(_vehicleRoot, weapon), Is.EqualTo(0f).Within(0.5f), "砲塔の向きが戻らない");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.True, "装填中から装填済みに戻らない");
            Assert.That(Read<float>(weapon, nameof(Weapon.reloadTimer)), Is.EqualTo(0f), "装填の時間が 0 に戻らない");
            Assert.That(Read<int>(weapon, nameof(Weapon.rearms)), Is.EqualTo(rearms + 1), "角度・装填を戻したのが 1 回でない（Life の世代の通知でも戻した）");
            Assert.That(Read<int>(weapon, nameof(Weapon.fireNumber)), Is.EqualTo(3), "発射の番号を戻した");
            Assert.That(Read<int>(weapon, nameof(Weapon.lastOwnFire)), Is.EqualTo(3), "自分の最後の発射の番号を戻した");
            Assert.That(Read<Vector3>(weapon, nameof(Weapon.firePosition)), Is.EqualTo(Vector3.zero), "前の発射の位置が残っている");
            Assert.That(Read<Vector3>(weapon, nameof(Weapon.fireDirection)), Is.EqualTo(Vector3.zero), "前の発射の向きが残っている");
            Assert.That(Read<int>(weapon, nameof(Weapon.resetStarts)), Is.EqualTo(1), "適用を 1 回だけ始めていない");
            Assert.That(Read<int>(weapon, nameof(Weapon.resetApplied)), Is.EqualTo(1), "初期化を終えて適用済みにしない");

            yield return null;
            yield return null;
            Assert.That(Read<int>(weapon, nameof(Weapon.requestedCount)), Is.GreaterThan(requested), "戻した状態を送らない");
            weapon.OnPreSerialization();
            Assert.That(Read<int>(weapon, nameof(Weapon.syncResetApplied)), Is.EqualTo(1), "送る状態に適用済みの番号が載らない");
            Assert.That(Read<float>(weapon, nameof(Weapon.syncYaw)), Is.EqualTo(0f), "送る状態の左右の角度");
            Assert.That(Flag(weapon, nameof(Weapon.syncLoaded)), Is.True, "送る状態の装填");
            Assert.That(Read<int>(weapon, nameof(Weapon.syncFireNumber)), Is.EqualTo(3), "送る状態の発射の番号");
            Assert.That(Read<Vector3>(weapon, nameof(Weapon.syncFireDirection)), Is.EqualTo(Vector3.zero), "送る状態に前の発射の向きが載っている");
        }

        [UnityTest]
        public IEnumerator 武器が先に戻した後に届いたLifeの手動の世代では照準と装填を戻さずLifeが先に届いても武器は受付のRで1回だけ戻し通常の復活では従来どおり戻す()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            UdonBehaviour weapon = WeaponUdon;

            // 自分の車両の車体と Life だけを A のものにし、武器は自分に残す（Life と武器のオーナーが別の端末）。
            Session.SetOwner(a, _vehicleRoot);
            yield return null;
            yield return null;
            Assert.That(Flag(LifeUdon, nameof(Life.isOwnerMode)), Is.False, "Life が A に移っていない（判定にならない）");
            Assert.That(Flag(weapon, nameof(Weapon.isOwnerMode)), Is.True, "武器が自分に残っていない（判定にならない）");
            var empty = new[] { -1, -1 };
            float now = Time.realtimeSinceStartup;

            // 武器が先：受付の R で武器だけを戻す（Life は A が戻す）。
            Aim(weapon, 40f, false);
            InjectRequest(b.playerId, 0);
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(0f), "武器が受付の R で照準を戻さない");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.True, "武器が受付の R で装填済みに戻さない");
            Assert.That(Read<int>(LifeUdon, nameof(Life.resetStarts)), Is.EqualTo(0), "A の Life を自分が戻した（判定にならない）");
            int rearms = Read<int>(weapon, nameof(Weapon.rearms));

            // 撃ち直して照準を変えた後に、A の Life の手動の世代が届いた。照準・装填を二度戻さない。
            Aim(weapon, 30f, false);
            InjectLife(LifeUdon, now + 0.1f, 100, 1, empty, empty, 1);
            Assert.That(RespawnGeneration, Is.EqualTo(1), "Life の手動の世代を受けない（判定にならない）");
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(30f), "後から届いた Life の通知で、新しい照準を戻した");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.False, "後から届いた Life の通知で、撃ち直した後の装填を戻した");
            Assert.That(Read<int>(weapon, nameof(Weapon.rearms)), Is.EqualTo(rearms), "後から届いた Life の通知で、角度・装填をもう一度戻した");

            // 通常の復活（Life の番号は同じまま世代が進む）は、従来どおり Life の通知で戻す。
            InjectLife(LifeUdon, now + 0.2f, 100, 2, empty, empty, 1);
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(0f), "通常の復活で照準を戻さない");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.True, "通常の復活で装填済みに戻さない");
            Assert.That(Read<int>(weapon, nameof(Weapon.rearms)), Is.EqualTo(rearms + 1), "通常の復活で角度・装填を 1 回戻さない");

            // Life が先：受付を A に渡し、この端末が R=2 を知る前に A の Life の手動の世代が届いた。Life の通知では戻さない。
            yield return GiveReset(a);
            Aim(weapon, 30f, false);
            InjectLife(LifeUdon, now + 0.3f, 100, 3, empty, empty, 2);
            Assert.That(RespawnGeneration, Is.EqualTo(3), "Life の手動の世代を受けない（判定にならない）");
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(30f), "R を知る前に届いた Life の手動の世代で照準を戻した");
            Assert.That(Read<int>(weapon, nameof(Weapon.resetStarts)), Is.EqualTo(1), "R を知る前に武器が適用を始めた");

            // 後から届いた受付の R で、武器が 1 回だけ戻して適用済みにする。同じ R をもう一度受けても戻さない。
            InjectReset(2);
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(0f), "受付の R で照準を戻さない");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.True, "受付の R で装填済みに戻さない");
            Assert.That(Read<int>(weapon, nameof(Weapon.resetApplied)), Is.EqualTo(2), "R=2 を適用済みにしない");
            InjectReset(2);
            Assert.That(Read<int>(weapon, nameof(Weapon.resetStarts)), Is.EqualTo(2), "武器の適用を始めた数（R=1 と R=2 で 1 回ずつ）");
            Assert.That(Read<int>(weapon, nameof(Weapon.rearms)), Is.EqualTo(rearms + 2), "R=2 で角度・装填を戻したのが 1 回でない");
        }

        [UnityTest]
        public IEnumerator 武器の所有権を受けた新しいオーナーは前のオーナーが適用済みにして撃ち直した照準と装填を引き継ぎ後から届いたLifeの手動の世代でも戻さない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            UdonBehaviour weapon = WeaponUdon;
            yield return GiveVehicle(a, _vehicleRoot);
            InjectRequest(b.playerId, 0);
            Assert.That(Read<int>(weapon, nameof(Weapon.resetStarts)), Is.EqualTo(0), "A の武器を自分が戻した（判定にならない）");

            // A が R=1 を適用済みにした後に、照準を変えて撃ち直した状態。
            float now = Time.realtimeSinceStartup;
            Vector3 position = _vehicleRoot.transform.position + new Vector3(0f, 20f, 0f);
            InjectWeapon(weapon, now, 30f, 5f, false, 2, position, Vector3.up, 1);
            Assert.That(Read<int>(weapon, nameof(Weapon.resetApplied)), Is.EqualTo(1), "A の適用済みの番号を受けない（判定にならない）");
            int rearms = Read<int>(weapon, nameof(Weapon.rearms));

            // A が退出して、武器の所有権が来た（車体と Life は A のまま）。
            Session.SetOwner(Networking.LocalPlayer, WeaponObject);
            yield return null;
            yield return null;
            Assert.That(Flag(weapon, nameof(Weapon.isOwnerMode)), Is.True, "武器の所有権が来ていない（判定にならない）");
            Assert.That(Read<int>(weapon, nameof(Weapon.resetStarts)), Is.EqualTo(0), "引き継いだ適用済みの R で、もう一度適用を始めた");
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(30f).Within(0.01f), "引き継いだ照準を戻した");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.False, "装填中を引き継がない（装填は最初から数え直す）");

            // A の Life の手動の世代（R=1）が後から届いても、照準・装填を戻さない。
            InjectLife(LifeUdon, now + 0.1f, 100, 1, new[] { -1, -1 }, new[] { -1, -1 }, 1);
            Assert.That(RespawnGeneration, Is.EqualTo(1), "Life の手動の世代を受けない（判定にならない）");
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(30f).Within(0.01f), "後から届いた Life の通知で、引き継いだ照準を戻した");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.False, "後から届いた Life の通知で、装填済みにした");
            Assert.That(Read<int>(weapon, nameof(Weapon.rearms)), Is.EqualTo(rearms), "角度・装填をもう一度戻した");
            Assert.That(Read<int>(weapon, nameof(Weapon.fireNumber)), Is.EqualTo(2), "受けた発射の番号");
        }

        [UnityTest]
        public IEnumerator 通常の復活をまたいだ自分の弾は当たり手動の境界では前のRの弾が申告も着弾もなく止まり前の世代宛ての申告はHPを変えず新しい弾は1回だけ当たる()
        {
            yield return PlaceWithReset(new Vector3(0f, 0f, 20f));
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w =>
            {
                w.shellSpeed = 10f;
                w.shellGravity = 0f;
                w.respawnDelay = 0f;
            }));
            yield return PhysicsSeconds(0.5f);
            UdonBehaviour weapon = WeaponUdon;
            UdonBehaviour target = Regions(_other)[1];

            // 通常の復活：撃った後に自分の車両が破壊されて復活しても、飛んでいる弾は止めず、当たれば申告する（相打ちは有効）。
            yield return BoardAndHoldFire(true);
            yield return null;
            yield return null;
            HoldFire(false);
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(1), "飛んでいる自分の弾がない（判定にならない）");
            DestroyByHits(1);
            yield return WaitFor(() => RespawnGeneration == 1, 2f);
            Assert.That(RespawnGeneration, Is.EqualTo(1), "通常の復活が起きない（判定にならない）");
            Assert.That(RequestNumber, Is.EqualTo(0), "通常の復活で全体の R が進んだ");
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(1), "通常の復活で飛んでいる自分の弾を止めた");
            yield return WaitFor(() => Read<int>(target, nameof(Life.health)) < 100, 3f);
            Assert.That(Read<int>(target, nameof(Life.health)), Is.EqualTo(75), "通常の復活をまたいだ弾の命中が使われない");
            Assert.That(Read<int>(weapon, nameof(Weapon.sentHits)), Is.EqualTo(1));

            // 手動：撃った後に受けた全体リセットの境界で、前の R の弾を止める。止めた弾は申告せず、相手に当たらない。
            yield return BoardAndHoldFire(true);
            yield return null;
            yield return null;
            HoldFire(false);
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(1), "飛んでいる自分の弾がない（判定にならない）");
            int hits = Read<int>(weapon, nameof(Weapon.hitCount));
            int generation = Read<int>(target, nameof(Life.respawnGeneration));
            InjectRequest(a.playerId, 0);
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(0), "境界の前の R の自分の弾が止まらない");
            Assert.That(Read<int>(target, nameof(Life.health)), Is.EqualTo(100), "手動の 1 件で相手の HP が戻らない（判定にならない）");
            yield return WaitRealtime(2.5f);
            Assert.That(Read<int>(weapon, nameof(Weapon.hitCount)), Is.EqualTo(hits), "止めた弾が当たった");
            Assert.That(Read<int>(weapon, nameof(Weapon.sentHits)), Is.EqualTo(1), "止めた弾の命中を申告した");
            Assert.That(Read<int>(target, nameof(Life.health)), Is.EqualTo(100), "止めた弾で相手の HP が減った");
            Assert.That(Read<int>(target, nameof(Life.acceptedHits)), Is.EqualTo(1));

            // 手動の前の世代宛てに送られていた申告は、手動の後に届いても使わない（受ける側の世代の確かめ）。
            InjectHit(target, LocalId, OwnIndex, 9, generation);
            Assert.That(Read<int>(target, nameof(Life.lastHitResult)), Is.EqualTo(Life.HitOldGeneration), "前の世代宛ての申告を使った");
            Assert.That(Read<int>(target, nameof(Life.health)), Is.EqualTo(100), "前の世代宛ての申告で HP が減った");

            // 新しい R の弾は、相手の新しい世代に 1 回だけ当たる。入力が戻ってから、共通操作値に射撃を書く。
            yield return WaitFor(() => Flag(Part(typeof(YakimaTankDesktopInput)), nameof(YakimaTankDesktopInput.isActive)), 1f);
            StopAdapters();
            HoldFire(true);
            yield return null;
            yield return null;
            HoldFire(false);
            Assert.That(FireNumber, Is.EqualTo(3), "新しい R で撃たない（判定にならない）");
            yield return WaitFor(() => Read<int>(target, nameof(Life.health)) < 100, 3f);
            Assert.That(Read<int>(target, nameof(Life.health)), Is.EqualTo(75), "新しい R の弾が 1 回だけ当たらない");
            Assert.That(Read<int>(weapon, nameof(Weapon.sentHits)), Is.EqualTo(2), "新しい R の弾の命中を 1 回だけ申告しない");
            Assert.That(Read<int>(target, nameof(Life.acceptedHits)), Is.EqualTo(2));
            Assert.That(Read<int>(weapon, nameof(Weapon.droppedHits)), Is.EqualTo(0), "番号がそろっている命中を申告しなかった");
        }

        [UnityTest]
        public IEnumerator ほかの人の発射の見た目の弾は手動の境界で止まり前のRの状態とリセットの最初の状態では出さず新しいRの発射は出して後から届いた同じRでは止めない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _other);
            yield return GiveReset(a);
            UdonBehaviour weapon = Regions(_other)[2];
            Vector3 position = _other.transform.position + new Vector3(0f, 20f, 0f);
            float now = Time.realtimeSinceStartup;

            InjectWeapon(weapon, now, 0f, 0f, true, 1, position, Vector3.up, 0);
            InjectWeapon(weapon, now + 0.1f, 0f, 0f, false, 2, position, Vector3.up, 0);
            Assert.That(DisplayShellResets(_other), Is.EqualTo(new[] { 0 }), "見た目の弾が出ていない（判定にならない）");

            InjectReset(1);
            Assert.That(DisplayShellResets(_other), Is.Empty, "境界の前の R の見た目の弾が止まらない");

            // A が R を知る前に撃った発射（前の R の状態）は出さない。
            InjectWeapon(weapon, now + 0.2f, 0f, 0f, false, 3, position, Vector3.up, 0);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1), "前の R の状態の発射を出した");
            Assert.That(DisplayShellResets(_other), Is.Empty);

            // A のリセットの最初の状態（間の発射 4 は届かなかった）。向きが 0 なので、番号が変わっても前の発射を出さない。
            InjectWeapon(weapon, now + 0.3f, 0f, 0f, true, 4, Vector3.zero, Vector3.zero, 1);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1), "リセットの最初の状態で前の発射を出した");

            // 新しい R の発射は出す。
            InjectWeapon(weapon, now + 0.4f, 0f, 0f, false, 5, position, Vector3.up, 1);
            Assert.That(DisplayShellResets(_other), Is.EqualTo(new[] { 1 }), "新しい R の発射を出さない");

            // この端末が R=2 を知る前に、A が R=2 を適用して撃った。後から届いた R=2 は、前の R の弾だけを止める。
            InjectWeapon(weapon, now + 0.5f, 0f, 0f, false, 6, position, Vector3.up, 2);
            Assert.That(DisplayShellResets(_other), Is.EquivalentTo(new[] { 1, 2 }), "受付の R より先に届いた新しい R の発射を出さない");
            InjectReset(2);
            Assert.That(DisplayShellResets(_other), Is.EqualTo(new[] { 2 }), "後から届いた R で、新しい R の弾まで止めたか、前の R の弾を止めない");
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(3));
        }

        [UnityTest]
        public IEnumerator 撃った側が全体のRを知る前に相手の新しいLifeが届いていれば前のRの弾は当たっても新しい世代宛てに申告しない()
        {
            yield return PlaceWithReset(new Vector3(0f, 0f, 20f));
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return GiveVehicle(a, _other);
            UdonBehaviour target = Regions(_other)[1];
            InjectLife(target, Time.realtimeSinceStartup, 100, 1, new[] { -1, -1 }, new[] { -1, -1 }, 1);
            Assert.That(Read<int>(target, nameof(Life.resetApplied)), Is.EqualTo(1), "相手の新しい Life を受けない（判定にならない）");
            Assert.That(RequestNumber, Is.EqualTo(0), "この端末はまだ R を知らない（判定にならない）");

            yield return BoardAndHoldFire(true);
            UdonBehaviour weapon = WeaponUdon;
            yield return WaitFor(() => Read<int>(weapon, nameof(Weapon.hitCount)) > 0, 2f);
            HoldFire(false);
            Assert.That(Read<int>(weapon, nameof(Weapon.hitCount)), Is.EqualTo(1), "相手に当たっていない（判定にならない）");
            Assert.That(Read<int>(weapon, nameof(Weapon.lastHitVehicle)), Is.EqualTo(1), "当たった車両の番号（判定にならない）");
            Assert.That(Read<int>(weapon, nameof(Weapon.sentHits)), Is.EqualTo(0), "前の R の弾を、相手の新しい世代宛てに申告した");
            Assert.That(Read<int>(weapon, nameof(Weapon.droppedHits)), Is.EqualTo(1), "申告しなかった命中を数えない");
        }

        [UnityTest]
        public IEnumerator 座ったまま手動の1件を受けると着席と運転手と所有権を保ち全車の適用を見届けるまで入力を止め押したままの射撃は離すまで撃たず離して押すと1発撃つ()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");

            // 相手の車両の武器を A のものにし、A の状態が届くまで全車の適用を見届けられないようにする。
            UdonBehaviour otherWeapon = Regions(_other)[2];
            Session.SetOwner(a, otherWeapon.gameObject);
            yield return null;
            yield return null;

            // Desktop の入力の Update を止め、キーは PressDesktop で渡す（乗る操作の左クリックの試験と同じ）。
            UdonBehaviour desktop = Part(typeof(YakimaTankDesktopInput));
            UdonBehaviour control = Part(typeof(YakimaTankControlState));
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            desktop.enabled = false;
            yield return null;
            yield return Board();
            PressDesktop(desktop, true, false);
            yield return null;
            PressDesktop(desktop, true, true);
            yield return null;
            yield return null;
            Assert.That(FireNumber, Is.EqualTo(1), "乗って撃てていない（判定にならない）");
            yield return PhysicsSeconds(1f);
            var spawn = Read<Vector3>(_vehicle, nameof(YakimaTankVehicle.spawnPosition));
            Assert.That(Vector3.Distance(Body.position, spawn), Is.GreaterThan(0.3f), "走っていない（判定にならない）");
            Assert.That(Read<int>(SyncUdon, nameof(Sync.driverId)), Is.EqualTo(LocalId), "運転手になっていない（判定にならない）");

            InjectRequest(b.playerId, 0);
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.True, "健在な人を降ろした");
            Assert.That(Read<int>(seat, nameof(YakimaTankSeat.occupantId)), Is.EqualTo(LocalId), "座っている人が変わった");
            Assert.That(Read<int>(SyncUdon, nameof(Sync.driverId)), Is.EqualTo(LocalId), "運転手を外した");
            Assert.That(OwnerId(_vehicleRoot), Is.EqualTo(LocalId), "車体の所有権が動いた");
            Assert.That(OwnerId(WeaponObject), Is.EqualTo(LocalId), "武器の所有権が動いた");
            Assert.That(Flag(seat, nameof(YakimaTankSeat.inputHeld)), Is.True, "入力を止めない");
            Assert.That(Flag(desktop, nameof(YakimaTankDesktopInput.isActive)), Is.False, "入力元が有効のまま");
            Assert.That(Flag(control, nameof(YakimaTankControlState.fire)), Is.False, "押していた射撃が共通操作値に残っている");
            Assert.That(Read<float>(control, nameof(YakimaTankControlState.throttle)), Is.EqualTo(0f), "押していたアクセルが共通操作値に残っている");
            Assert.That(Flag(WeaponUdon, nameof(Weapon.loaded)), Is.True, "装填済みに戻っていない（判定にならない）");
            Assert.That(Vector3.Distance(Body.position, spawn), Is.LessThan(0.01f), "開始の位置に戻っていない（判定にならない）");

            // A の武器が終えるまでは、押し続けても（入力元が止まっているので、Update と同じく何も書かない）撃たず、走らない。
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 0.5f)
            {
                PressDesktop(desktop, true, true);
                yield return null;
            }

            Assert.That(AppliedVehicles, Is.EqualTo(1), "A の武器が終える前に 2 台目を完了に数えた（判定にならない）");
            Assert.That(Read<int>(seat, nameof(YakimaTankSeat.resetSettled)), Is.EqualTo(0), "全車の適用を見届ける前に見届けたことにした");
            Assert.That(Flag(desktop, nameof(YakimaTankDesktopInput.isActive)), Is.False, "全車の適用を見届ける前に入力を戻した");
            Assert.That(FireNumber, Is.EqualTo(1), "入力を止めている間に撃った");
            Assert.That(Vector3.Distance(Body.position, spawn), Is.LessThan(0.1f), "入力を止めている間に走った");

            // A が武器の初期化を終えて送った。この端末が全車の適用を見届けると、入力を戻す。
            InjectWeapon(otherWeapon, Time.realtimeSinceStartup, 0f, 0f, true, 0, Vector3.zero, Vector3.zero, 1);
            yield return WaitFor(() => Flag(desktop, nameof(YakimaTankDesktopInput.isActive)), 1f);
            Assert.That(Flag(desktop, nameof(YakimaTankDesktopInput.isActive)), Is.True, "全車の適用を見届けても入力を戻さない");
            Assert.That(Read<int>(_reset, nameof(Reset.settledRequest)), Is.EqualTo(1), "受付が全車の適用を見届けていない");
            Assert.That(Flag(seat, nameof(YakimaTankSeat.inputHeld)), Is.False, "入力を止めたまま");

            // 押したままの射撃は、離すまで撃たない。
            for (int frame = 0; frame < 5; frame++)
            {
                PressDesktop(desktop, true, true);
                yield return null;
            }

            Assert.That(Flag(control, nameof(YakimaTankControlState.fire)), Is.False, "押したままの射撃を、戻した後の射撃にした");
            Assert.That(FireNumber, Is.EqualTo(1), "押したままの射撃で撃った");

            // 離してから押すと 1 発撃つ。
            PressDesktop(desktop, true, false);
            yield return null;
            PressDesktop(desktop, true, true);
            yield return null;
            yield return null;
            PressDesktop(desktop, false, false);
            Assert.That(FireNumber, Is.EqualTo(2), "離してから押しても 1 発撃たない");
        }

        [UnityTest]
        public IEnumerator 所有権を待つ間に手動の1件を受けると乗車を取り消し所有権を動かさず後から届いた所有権の通知でも入力を戻さない()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return Board();
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            UdonBehaviour desktop = Part(typeof(YakimaTankDesktopInput));

            // ClientSim では所有権がすぐに来て待ちにならないので、待ちの状態（入力が無効）を作る。
            seat.SetProgramVariable(nameof(YakimaTankSeat.waitingOwnership), true);
            StopAdapters();
            int rootOwner = OwnerId(_vehicleRoot);
            int weaponOwner = OwnerId(WeaponObject);

            InjectRequest(a.playerId, 0);
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False, "所有権を待つ乗車を取り消さない");
            Assert.That(Flag(seat, nameof(YakimaTankSeat.waitingOwnership)), Is.False, "所有権の待ちが残っている");
            Assert.That(Read<int>(seat, nameof(YakimaTankSeat.occupantId)), Is.EqualTo(YakimaTankSeat.NoPlayer), "座った人が残っている");
            Assert.That(OwnerId(_vehicleRoot), Is.EqualTo(rootOwner), "リセットで車体の所有権を動かした");
            Assert.That(OwnerId(WeaponObject), Is.EqualTo(weaponOwner), "リセットで武器の所有権を動かした");

            // 遅れて届いた所有権の通知と、全車の適用の見届けだけでは、入力を戻さない。
            seat.SendCustomEvent(nameof(YakimaTankSeat._OnOwnerChanged));
            yield return WaitRealtime(0.2f);
            Assert.That(Read<int>(_reset, nameof(Reset.settledRequest)), Is.EqualTo(1), "全車の適用を見届けていない（判定にならない）");
            Assert.That(Flag(desktop, nameof(YakimaTankDesktopInput.isActive)), Is.False, "遅れて届いた所有権の通知か見届けで入力を戻した");
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False, "取り消した乗車が戻った");
        }

        [UnityTest]
        public IEnumerator 破壊で降ろされた人は手動の1件で最大HPに戻っても座らせ直さず乗車の判定が戻る()
        {
            yield return PlaceWithReset();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 100f));
            yield return PhysicsSeconds(0.2f);
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return Board();
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            DestroyByHits(1);
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False, "破壊で降ろされていない（判定にならない）");
            Assert.That(BoardingArea.enabled, Is.False, "破壊の間に乗車の判定が有効（判定にならない）");

            InjectRequest(a.playerId, 0);
            Assert.That(Health, Is.EqualTo(100), "手動の 1 件で最大 HP に戻らない（判定にならない）");
            yield return WaitRealtime(0.3f);
            Assert.That(Read<int>(_reset, nameof(Reset.settledRequest)), Is.EqualTo(1), "全車の適用を見届けていない（判定にならない）");
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False, "破壊で降ろされた人を座らせ直した");
            Assert.That(Read<int>(seat, nameof(YakimaTankSeat.occupantId)), Is.EqualTo(YakimaTankSeat.NoPlayer), "座った人がいる");
            Assert.That(BoardingArea.enabled, Is.True, "手動の後に乗車の判定が戻らない");
        }

        // ---- ボタンと表示（R5。SPEC §2。RST-UI／RST-REQ） ----

        /// <summary>UdonSharp は Interact を「_interact」の入口に置く。ボタンの当たり判定を押したときに VRChat が呼ぶ。</summary>
        private const string InteractEvent = "_interact";

        /// <summary>この端末の表示を作り直して、表示の状態を読む（Update の間隔を待たない）。</summary>
        private int RefreshedStatus()
        {
            _reset.SendCustomEvent(nameof(Reset._RefreshDisplay));
            return Read<int>(_reset, nameof(Reset.displayStatus));
        }

        /// <summary>中身が空の項目だけの一覧（消えた車両）か、0 台の一覧を置く。空の項目は車両へ知らせないので、ほかの一覧の車両は変わらない。</summary>
        private UdonBehaviour SpawnRegistryWithoutVehicles(int length)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RegistryPrefabPath);
            UdonBehaviour udon = YakimaTankPlayTuning.Spawn(prefab, Vector3.zero, Quaternion.identity).GetComponent<UdonBehaviour>();
            System.Type type = udon.GetProgramVariableType(nameof(YakimaTankVehicleRegistry.vehicles));
            udon.SetProgramVariable(nameof(YakimaTankVehicleRegistry.vehicles), System.Array.CreateInstance(type.GetElementType(), length));
            return udon;
        }

        [UnityTest]
        public IEnumerator ボタンを押した端末は受理まで要求中で受けたRで確かめた台数のリセット中になり全車の適用でリセット完了になる()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");

            // 受付は A、相手の車両の武器は B のもの。押した端末は受付のオーナーではなく、B の状態が届くまで 2 台目は未完。
            UdonBehaviour otherWeapon = Regions(_other)[2];
            Session.SetOwner(b, otherWeapon.gameObject);
            yield return GiveReset(a);
            Assert.That(RefreshedStatus(), Is.EqualTo(Reset.StatusReady), "手動リセット 0 件で全車がそろっていない（判定にならない）");

            _reset.SendCustomEvent(InteractEvent);
            Assert.That(Read<int>(_reset, nameof(Reset.sentRequests)), Is.EqualTo(1), "ボタンで要求を送らない");
            Assert.That(Read<int>(_reset, nameof(Reset.pendingBase)), Is.EqualTo(0), "押した基準を覚えていない");
            Assert.That(Read<int>(_reset, nameof(Reset.displayStatus)), Is.EqualTo(Reset.StatusRequested), "押した端末が要求中にならない");
            Assert.That(RequestNumber, Is.EqualTo(0), "受付のオーナーでない端末が R を進めた（判定にならない）");

            // A が受理して R=1 を送った。自分がオーナーの 5 領域は適用し、B の武器だけ未完。
            InjectReset(1);
            Assert.That(RefreshedStatus(), Is.EqualTo(Reset.StatusResetting), "受けた R でリセット中にならない（受理と完了を区別しない）");
            Assert.That(Read<int>(_reset, nameof(Reset.displayApplied)), Is.EqualTo(1), "確かめた台数");
            Assert.That(Read<int>(_reset, nameof(Reset.displayTotal)), Is.EqualTo(2), "一覧の台数");
            Assert.That(Flag(_reset, nameof(Reset.displayInputHeld)), Is.True, "全車の適用を見届けるまで入力を止めている理由を出さない（R4）");

            // B が武器の初期化を終えて送った。Update で全車の適用を見届ける。
            InjectWeapon(otherWeapon, Time.realtimeSinceStartup, 0f, 0f, true, 0, Vector3.zero, Vector3.zero, 1);
            yield return null;
            Assert.That(RefreshedStatus(), Is.EqualTo(Reset.StatusDone), "全車が適用してもリセット完了にならない");
            Assert.That(Read<int>(_reset, nameof(Reset.displayApplied)), Is.EqualTo(2), "確かめた台数");
            Assert.That(Flag(_reset, nameof(Reset.displayInputHeld)), Is.False, "全車の適用を見届けた後も入力を止めている");

            // 完了の後にもう一度押すと、要求中に戻る（2 件目）。
            _reset.SendCustomEvent(InteractEvent);
            Assert.That(Read<int>(_reset, nameof(Reset.pendingBase)), Is.EqualTo(1), "完了の後の押下の基準");
            Assert.That(Read<int>(_reset, nameof(Reset.displayStatus)), Is.EqualTo(Reset.StatusRequested), "完了の後の押下が要求中にならない");
        }

        [UnityTest]
        public IEnumerator 全車リセットの間はBotの行も進んだ台数を出して変更を断り選択を保ち全車が終えると変更できる()
        {
            yield return PlaceWithPanel();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            RequestBot(a.playerId, 0, 0, YakimaTankBotModeSettings.ModeAttack);
            SendBot();

            // 相手の車両の武器を A のものにして、A の状態が届くまで R=1 を未完にする。
            UdonBehaviour otherWeapon = Regions(_other)[2];
            Session.SetOwner(a, otherWeapon.gameObject);
            yield return null;
            yield return null;
            _reset.SendCustomEvent(InteractEvent);
            Assert.That(RequestNumber, Is.EqualTo(1), "R が進まない（判定にならない）");
            yield return WaitPanel();
            AssertRow(0, "HP 100/100・稼働", NotConnected, "リセット中 1/2・変更不可", YakimaTankBotModeSettings.ModeAttack, "リセット中");
            AssertRow(1, "HP 100/100・稼働", "停止", "リセット中 1/2・変更不可", YakimaTankBotModeSettings.ModeNone, "リセット中");
            PressPanel(PanelButton(0, YakimaTankBotModeSettings.ModeNone));
            Assert.That(Read<int>(_bot, nameof(YakimaTankBotModeSettings.sentRequests)), Is.EqualTo(0), "リセット中の押下を送った");

            InjectWeapon(otherWeapon, Time.realtimeSinceStartup, 0f, 0f, true, 0, Vector3.zero, Vector3.zero, 1);
            yield return WaitPanel();
            AssertRow(0, "HP 100/100・稼働", NotConnected, FreeToChange, YakimaTankBotModeSettings.ModeAttack, "全車が終えた後");
            PressPanel(PanelButton(0, YakimaTankBotModeSettings.ModeNone));
            SendBot();
            yield return WaitSettle();
            AssertRow(0, "HP 100/100・稼働", "停止", "反映済み", YakimaTankBotModeSettings.ModeNone, "全車が終えた後の変更");
        }

        [UnityTest]
        public IEnumerator 受理されない要求や欠けた車両や0台の一覧では完了を出さず押しても送らず欠けた間は入力を止めた理由を出す()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");

            // 受理されない要求（負の基準）では R が進まず、完了を出さない。
            InjectRequest(a.playerId, -1);
            Assert.That(Read<int>(_reset, nameof(Reset.lastRequestResult)), Is.EqualTo(Reset.RequestBadBase), "負の基準を弾かない（判定にならない）");
            Assert.That(RequestNumber, Is.EqualTo(0), "受理されない要求で R が進んだ");
            Assert.That(RefreshedStatus(), Is.EqualTo(Reset.StatusReady), "受理されない要求で完了を出した");

            // 一覧の車両が消えた（空の項目）。押しても送らない。
            _reset.SetProgramVariable(nameof(Reset.registry), SpawnRegistryWithoutVehicles(2));
            yield return null;
            Assert.That(RefreshedStatus(), Is.EqualTo(Reset.StatusMissing), "欠けた車両の理由を出さない");
            int sent = Read<int>(_reset, nameof(Reset.sentRequests));
            _reset.SendCustomEvent(InteractEvent);
            Assert.That(Read<int>(_reset, nameof(Reset.sentRequests)), Is.EqualTo(sent), "欠けた一覧で要求を送った");
            Assert.That(Read<int>(_reset, nameof(Reset.displayStatus)), Is.EqualTo(Reset.StatusMissing), "押した後に欠けた車両の理由が消えた");

            // 欠けたまま新しい R を受けた。全車の適用を見届けられないので、座っている人の入力を止めた理由を出し、完了を出さない。
            yield return GiveReset(a);
            InjectReset(1);
            yield return null;
            Assert.That(RefreshedStatus(), Is.EqualTo(Reset.StatusMissing), "欠けたまま R を受けて完了かリセット中を出した");
            Assert.That(Flag(_reset, nameof(Reset.displayInputHeld)), Is.True, "欠けた一覧で入力を止めている理由を出さない（R4）");

            // 0 台の一覧。0/0 を完了にしない。
            _reset.SetProgramVariable(nameof(Reset.registry), SpawnRegistryWithoutVehicles(0));
            yield return null;
            Assert.That(RefreshedStatus(), Is.EqualTo(Reset.StatusNoVehicles), "0 台の理由を出さない");
            sent = Read<int>(_reset, nameof(Reset.sentRequests));
            _reset.SendCustomEvent(InteractEvent);
            Assert.That(Read<int>(_reset, nameof(Reset.sentRequests)), Is.EqualTo(sent), "0 台の一覧で要求を送った");
            Assert.That(Read<int>(_reset, nameof(Reset.displayStatus)), Is.EqualTo(Reset.StatusNoVehicles), "0 台で完了を出した");
        }

        [UnityTest]
        public IEnumerator 一覧がない0台の一覧欠けた車両欠けたLifeや武器の参照では操作を認めず戻すと認める()
        {
            yield return PlaceWithReset();
            AssertSettled(2, "欠けていない（判定にならない）");
            object registry = _reset.GetProgramVariable(nameof(Reset.registry));

            _reset.SetProgramVariable(nameof(Reset.registry), null);
            AssertHeld(Reset.HoldMissingRegistry, 0, "一覧がない");
            _reset.SetProgramVariable(nameof(Reset.registry), SpawnRegistryWithoutVehicles(0));
            AssertHeld(Reset.HoldMissingRegistry, 0, "0 台の一覧");
            _reset.SetProgramVariable(nameof(Reset.registry), SpawnRegistryWithoutVehicles(2));
            AssertHeld(Reset.HoldMissingTarget, 0, "一覧の車両が欠けた");
            _reset.SetProgramVariable(nameof(Reset.registry), registry);

            // 1 台の参照だけが欠けても、残りの車両で完了にしない。
            UdonBehaviour vehicle = YakimaTankRuntimeValues.FindVehicle(_other);
            UdonBehaviour sync = Regions(_other)[0];
            foreach ((UdonBehaviour holder, string field) in new[] { (vehicle, nameof(YakimaTankVehicle.life)), (sync, nameof(Sync.weapon)), (sync, nameof(Sync.vehicle)) })
            {
                object kept = holder.GetProgramVariable(field);
                holder.SetProgramVariable(field, null);
                AssertHeld(Reset.HoldMissingTarget, 0, field + " の参照が欠けた");
                holder.SetProgramVariable(field, kept);
            }

            AssertSettled(2, "参照を戻した");
        }
    }
}
