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
    /// Life と車体は、適用を始めた呼出しの中で初期化を終えて適用済みにする（R3）。武器の初期化は R4 で結線するので、武器の完了は入口（_CompleteReset）で表す。
    /// 自分の車両は一覧の 0 番、相手は 1 番。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private UdonBehaviour _reset;

        private int RequestNumber => Read<int>(_reset, nameof(Reset.request));

        private int AppliedVehicles => CallReturning<int>(_reset, nameof(Reset._CountApplied));

        /// <summary>自分の車両と相手の車両、2 台の一覧、その一覧を参照する受付を置く。全部ローカルのプレイヤーのもの。</summary>
        private IEnumerator PlaceWithReset()
        {
            yield return Place(withPlayer: true);
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(30f, 0f, 0f), _vehicleRoot.transform.rotation);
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
        /// </summary>
        private static void InjectApplied(GameObject root, int sender, float sendTime, int applied, byte format = Sync.SyncFormat, int health = 100, bool loaded = true,
            Vector3? position = null)
        {
            UdonBehaviour[] regions = Regions(root);
            InjectInto(regions[0], sender, Read<int>(regions[0], nameof(Sync.epoch)), sendTime, position ?? root.transform.position, root.transform.rotation, Vector3.zero, true,
                applied: applied, format: format);
            InjectLife(regions[1], sendTime, health, 0, new[] { -1, -1 }, new[] { -1, -1 }, applied, format);
            InjectWeapon(regions[2], sendTime, 0f, 0f, loaded, 0, Vector3.zero, Vector3.zero, applied, format);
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

        /// <summary>初期化を終えたときの入口で、初期化の完了を表す。Life と車体は R3 で初期化を終えて済んでいるので、呼んでも変わらない。</summary>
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
        public IEnumerator 同じ基準の2つの要求は1件にまとまり3領域が全車で適用を終えるまで完了に数えず終えた後の別の押下で2件目になる()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");

            InjectRequest(a.playerId, 0);
            InjectRequest(b.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "同じ基準 0 の 2 つの要求で R が 1 つだけ進まない");
            Assert.That(Read<int>(_reset, nameof(Reset.acceptedRequests)), Is.EqualTo(1), "受理した数");
            Assert.That(Read<int>(_reset, nameof(Reset.mergedRequests)), Is.EqualTo(1), "合流した数");

            // 自分がオーナーの 6 領域に配られ、適用を 1 回ずつ始める。Life と車体は初期化を終えて適用済みにする。武器の初期化は R4 で結線するので、まだ適用済みにしない。
            foreach (GameObject root in new[] { _vehicleRoot, _other })
            {
                AssertRegions(root, nameof(Sync.resetRequest), 1, "R が配られない");
                AssertRegions(root, nameof(Sync.resetStarts), 1, "適用を 1 回だけ始めていない");
                AssertEach(root, nameof(Sync.resetApplied), 1, 1, 0, "Life と車体だけが初期化を終えて適用済みになっていない");
            }

            Assert.That(AppliedVehicles, Is.EqualTo(0), "武器が初期化を終える前に完了に数えた");

            UdonBehaviour[] own = Regions(_vehicleRoot);
            UdonBehaviour[] other = Regions(_other);
            Complete(own[2]);
            Assert.That(AppliedVehicles, Is.EqualTo(1), "武器だけ未完の 2 台目を完了に数えた");
            Assert.That(CallReturning<bool>(_reset, nameof(Reset._RequestReset)), Is.False, "1 領域が未完のまま次の押下を送った");
            Assert.That(RequestNumber, Is.EqualTo(1), "未完のまま R が進んだ");

            // 適用済みの番号は、その領域の状態と同じ送信で送る。
            own[0].OnPreSerialization();
            own[1].OnPreSerialization();
            own[2].OnPreSerialization();
            AssertRegions(_vehicleRoot, nameof(Sync.syncResetApplied), 1, "送る状態に適用済みの番号が載らない");

            Complete(other[2]);
            Assert.That(AppliedVehicles, Is.EqualTo(2), "全車の 3 領域が終えたのに完了に数えない");
            Assert.That(CallReturning<bool>(_reset, nameof(Reset._RequestReset)), Is.True, "完了後の押下を送らない");
            Assert.That(RequestNumber, Is.EqualTo(2), "完了後の別の押下で R が 2 にならない");
            Assert.That(Read<int>(_reset, nameof(Reset.acceptedRequests)), Is.EqualTo(2), "完了後の別の押下が 2 件目にならない");
            Assert.That(Read<int>(_reset, nameof(Reset.pendingBase)), Is.EqualTo(Reset.Unknown), "受理された押下が残っている");
            AssertRegions(_other, nameof(Sync.resetStarts), 2, "2 件目の R で適用を 1 回ずつ始めない");
            Assert.That(AppliedVehicles, Is.EqualTo(0), "2 件目の R をまだ適用していないのに完了に数えた");
        }

        [UnityTest]
        public IEnumerator 前のRが全車で完了する前に届いた同じ基準の要求は待たせ完了を見届けてから1件だけ進める()
        {
            yield return PlaceWithReset();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "1 件目を受理しない（判定にならない）");

            // 押した人の画面では完了していたが、受付の画面ではまだ完了していない要求（受付の見え方が遅れている）。
            InjectRequest(a.playerId, 1);
            InjectRequest(b.playerId, 1);
            Assert.That(Read<int>(_reset, nameof(Reset.lastRequestResult)), Is.EqualTo(Reset.RequestHold), "前の R が未完の要求を待たせない");
            Assert.That(Read<int>(_reset, nameof(Reset.heldRequests)), Is.EqualTo(1), "同じ基準の 2 つを 1 つにまとめて待たせない");
            yield return WaitRealtime(Reset.HeldRecheckInterval + 0.3f);
            Assert.That(RequestNumber, Is.EqualTo(1), "未完のまま待たせた要求で R が進んだ");

            Complete(Regions(_vehicleRoot));
            Complete(Regions(_other));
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
            AssertEach(_other, nameof(Sync.resetApplied), 1, 1, 0, "Life と車体が初期化を終えて適用済みにしないか、武器が初期化の前に適用済みにした");

            InjectReset(1);
            AssertRegions(_other, nameof(Sync.resetStarts), 1, "同じ R をもう一度受けて、初期化をもう一度始めた");

            Complete(Regions(_other));
            AssertRegions(_other, nameof(Sync.resetApplied), 1, "初期化を終えても適用済みにしない");
            InjectReset(1);
            AssertRegions(_other, nameof(Sync.resetStarts), 1, "既に適用した R で、初期化をもう一度始めた");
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

            // Life と車体は適用を始めた呼出しの中で終える。初期化を遅れて終えうるのは、R4 で結線するまでの武器。
            yield return GiveVehicle(b, _vehicleRoot);
            UdonBehaviour life = Regions(_vehicleRoot)[1];
            int lifeRequests = Read<int>(life, nameof(Life.requestedCount));
            Complete(Regions(_vehicleRoot));
            AssertEach(_vehicleRoot, nameof(Sync.resetApplied), 1, 1, 0, "権限を失った武器が適用済みを書いたか、権限があった間に終えた Life と車体の番号が戻った");
            AssertEach(_vehicleRoot, nameof(Sync.resetApplying), 1, 1, 0, "権限を失った武器が始めた適用を手放さない");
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

            Assert.That(applied, Is.EqualTo(new[] { 1, 1, 0 }), "所有権の通知の前に、実際のオーナーでない領域が適用済みを書いた（車体・Life・武器）");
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
            AssertEach(clone, nameof(Sync.resetApplied), 3, 3, 2, "Life と車体が初期化を終えて R=3 を適用済みにしないか、武器が初期化の前に適用済みにした");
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
            AssertEach(clone, nameof(Sync.resetApplied), 1, 1, 0, "初代のオーナーが初期基準の 0 から R=1 を適用しない（武器は R4 まで初期基準のまま）");
            AssertRegions(clone, nameof(Sync.resetStarts), 1, "Start の後に 1 回だけ適用を始めない");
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

            AssertEach(_vehicleRoot, nameof(Sync.resetApplied), 1, 1, 0, "Life と車体が初期化を終えて適用済みにしない（武器は R4）");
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
            AssertEach(_vehicleRoot, nameof(Sync.resetApplied), 1, 1, 0, "Life と車体が適用済みにしない（武器は R4）");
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
            AssertEach(_vehicleRoot, nameof(Sync.resetApplied), 1, 1, 0, "手動の 1 件を適用しない（判定にならない）");
            var spawn = Read<Vector3>(_vehicle, nameof(YakimaTankVehicle.spawnPosition));
            int generation = RespawnGeneration;
            int vehicleGeneration = Read<int>(_vehicle, nameof(YakimaTankVehicle.generation));
            int[] starts = Counts(_vehicleRoot, nameof(Sync.resetStarts));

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
            yield return WaitRealtime(Life.RetryDelay + 0.3f);

            Assert.That(Counts(_vehicleRoot, nameof(Sync.resetStarts)), Is.EqualTo(starts), "同じ R で適用をもう一度始めた（車体・Life・武器）");
            Assert.That(RespawnGeneration, Is.EqualTo(generation), "同じ R で世代がもう一度進んだ");
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.generation)), Is.EqualTo(vehicleGeneration), "同じ R で車体をもう一度初期化した");
            Assert.That(Vector3.Distance(Body.position, spawn), Is.GreaterThan(0.3f), "走り直した車両が開始姿勢へ巻き戻った");
            AssertEach(_vehicleRoot, nameof(Sync.resetApplied), 1, 1, 0, "適用済みの番号が変わった");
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
            AssertEach(_vehicleRoot, nameof(Sync.resetApplied), 0, 1, 0, "置けなかった車体を適用済みにしたか、Life が適用しない");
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
            AssertEach(_other, nameof(Sync.resetApplied), 2, 2, 0, "Life と車体が 2 つの R を 1 回の初期化で適用しない（武器は R4）");
            Assert.That(Read<int>(life, nameof(Life.respawnGeneration)), Is.EqualTo(1), "Start の前に知った 2 つの R で、世代が 1 つだけ進まない");
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(100));
            AssertPresentation(life, 1, 1, "Start の後は、適用後の最新の世代の 1 件だけ");
            Assert.That(Flag(life, nameof(Life.presentationPending)), Is.True, "表示先がないのに、初期化を渡し済みにした");
        }
    }
}
