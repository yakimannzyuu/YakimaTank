using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using VRC.Udon.Common;
using Yakimannzyuu.YakimaTank.Editor;
using Yakimannzyuu.YakimaTank.Editor.Tests;
using Effects = Yakimannzyuu.YakimaTank.YakimaTankVehicleEffects;
using Weapon = Yakimannzyuu.YakimaTank.YakimaTankWeaponSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 砲塔・装填・発射の同期（仕様書 0.5.0 の 3 節の PlayMode）と、発砲・着弾の表示（#15 の FX-FIR-01・FX-IMP-01）。
    /// ClientSim は別のクライアントからの受信を再現できないので、受ける状態は <see cref="YakimaTankWeaponSync._AcceptState"/> に直接入れる。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private UdonBehaviour WeaponUdon => Part(typeof(Weapon));

        private GameObject WeaponObject => WeaponUdon.gameObject;

        private int FireNumber => Read<int>(WeaponUdon, nameof(Weapon.fireNumber));

        /// <summary>座って、入力アダプターを止め、射撃の入力を共通操作値に直接書けるようにする。</summary>
        private IEnumerator BoardAndHoldFire(bool fire)
        {
            yield return Board();
            StopAdapters();
            Part(typeof(YakimaTankControlState)).SetProgramVariable(nameof(YakimaTankControlState.fire), fire);
        }

        private void HoldFire(bool fire)
        {
            Part(typeof(YakimaTankControlState)).SetProgramVariable(nameof(YakimaTankControlState.fire), fire);
        }

        /// <summary>
        /// Desktop の入力に、射撃のボタン（左クリック）の状態を渡す。試験からは生のマウスのボタンを押せないので、Update と同じ関数を呼ぶ。
        /// ほかのキーと視点は、引数の変数の初期値（押していない・長さ 0 の視点で入力 0）のまま。
        /// UdonSharp は、引数のある関数の入口を「__0_関数の名前」に、引数を「__0_引数の名前__param」の変数に置く
        /// （SDK 3.10.6 の UdonSharp の CompilationContext.BuildMethodLayout）。変数の名前が変わったら、変数がないことで分かる。
        /// 入口の名前が変わると呼び出しが黙って捨てられるので、呼んだ側の試験で、離してから押したボタンが射撃の入力になることも見る。
        /// </summary>
        private static void PressDesktopFire(UdonBehaviour desktop, bool pressed)
        {
            const string entry = "__0_" + nameof(YakimaTankDesktopInput._ApplyKeys);
            const string fire = "__0_fire__param";
            Assert.That(desktop.GetProgramVariableType(fire), Is.EqualTo(typeof(bool)), "Desktop の入力に " + fire + " の変数がない");
            desktop.SetProgramVariable(fire, pressed);
            desktop.SendCustomEvent(entry);
        }

        /// <summary>受ける武器の状態を入れる。applied は #7 の適用済みの番号（既定は初期基準の 0）、format は形式（既定は今の形式）。</summary>
        private static void InjectWeapon(UdonBehaviour weapon, float sendTime, float yaw, float pitch, bool loaded, int fireNumber, Vector3 position, Vector3 direction,
            int applied = 0, byte format = Weapon.SyncFormat)
        {
            weapon.SetProgramVariable(nameof(Weapon.syncFormat), format);
            weapon.SetProgramVariable(nameof(Weapon.syncResetApplied), applied);
            weapon.SetProgramVariable(nameof(Weapon.syncYaw), yaw);
            weapon.SetProgramVariable(nameof(Weapon.syncPitch), pitch);
            weapon.SetProgramVariable(nameof(Weapon.syncLoaded), loaded);
            weapon.SetProgramVariable(nameof(Weapon.syncFireNumber), fireNumber);
            weapon.SetProgramVariable(nameof(Weapon.syncFirePosition), position);
            weapon.SetProgramVariable(nameof(Weapon.syncFireDirection), direction);
            weapon.SetProgramVariable(nameof(Weapon.incomingSendTime), sendTime);
            weapon.SendCustomEvent(nameof(Weapon._AcceptState));
        }

        private int ActiveShells(GameObject root, bool counting)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditor.UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankShell))
                .Count(b => Flag(b, nameof(YakimaTankShell.active)) && Flag(b, nameof(YakimaTankShell.counting)) == counting);
        }

        [UnityTest]
        public IEnumerator 車体と武器の所有権がほかの人にあっても座ると続けて両方を取り両方そろってから入力が有効になる()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, _vehicleRoot);
            Session.SetOwner(other, WeaponObject);
            yield return null;
            Assert.That(Flag(WeaponUdon, nameof(Weapon.isOwnerMode)), Is.False, "武器がほかの人のもの（判定にならない）");

            yield return Board();
            yield return null;

            Assert.That(Flag(SyncUdon, nameof(YakimaTankVehicleSync.isOwnerMode)), Is.True, "車体の所有権の通知が来ない");
            Assert.That(Flag(WeaponUdon, nameof(Weapon.isOwnerMode)), Is.True, "武器の所有権の通知が来ない");
            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.waitingOwnership)), Is.False);
            Assert.That(Flag(Part(typeof(YakimaTankDesktopInput)), nameof(YakimaTankDesktopInput.isActive)), Is.True);
        }

        [UnityTest]
        public IEnumerator 所有権を待つ間は射撃の入力があっても撃たず両方そろうと撃つ()
        {
            yield return Place(withPlayer: true);
            yield return BoardAndHoldFire(false);
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));

            // ClientSim では所有権がすぐに来て待ちにならないので、待ちの状態を作る。
            seat.SetProgramVariable(nameof(YakimaTankSeat.waitingOwnership), true);
            HoldFire(true);
            yield return null;
            yield return null;
            Assert.That(FireNumber, Is.EqualTo(0), "待つ間に撃った");

            seat.SetProgramVariable(nameof(YakimaTankSeat.waitingOwnership), false);
            yield return null;
            yield return null;
            Assert.That(FireNumber, Is.EqualTo(1), "そろったのに撃たない");
        }

        [UnityTest]
        public IEnumerator 所有権を待つ間に片方だけほかの人へ移っても降ろさず待ちの確かめで両方そろっていなければ降ろす()
        {
            yield return Place(withPlayer: true);
            yield return Board();
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));

            // ClientSim では所有権がすぐに来て待ちにならないので、待ちの状態（入力が無効・待ちの確かめが 1 つ残る）を作る。
            int checks = Read<int>(seat, nameof(YakimaTankSeat.ownershipChecks));
            seat.SetProgramVariable(nameof(YakimaTankSeat.waitingOwnership), true);
            seat.SetProgramVariable(nameof(YakimaTankSeat.ownershipWaits), checks + 1);
            StopAdapters();

            Session.SetOwner(Session.SpawnRemotePlayer("B"), WeaponObject);
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.True, "待つ間に片方がほかの人へ移っただけで降ろした");

            seat.SendCustomEvent(nameof(YakimaTankSeat._CheckOwnershipTimeout));
            yield return null;
            Assert.That(Flag(seat, nameof(YakimaTankSeat.localSeated)), Is.False, "待ちの確かめで、両方そろっていないのに降ろさない");
        }

        [UnityTest]
        public IEnumerator Desktopで乗る操作の左クリックを押したままでは撃たず離してから押すと撃つ()
        {
            yield return Place(withPlayer: true);
            UdonBehaviour desktop = Part(typeof(YakimaTankDesktopInput));
            UdonBehaviour control = Part(typeof(YakimaTankControlState));

            // Desktop の入力の Update を止め（生のマウスのボタンは押されていないと読むため）、ボタンの状態は PressDesktopFire で渡す。
            // 止めた UdonBehaviour でも、座席からの有効・無効の切り替えと PressDesktopFire の呼び出しは届く。
            // 止めた次のフレームまでは Update が 1 回走る（UdonManager は Update の登録の解除を、そのフレームの Update の後に反映する）ので、1 フレーム待ってから乗る。
            desktop.enabled = false;
            yield return null;

            // 乗る操作（Interact）と射撃は、どちらも左クリック。乗ったとき、乗る操作のボタンはまだ押されている。
            yield return Board();
            Assert.That(Flag(desktop, nameof(YakimaTankDesktopInput.isActive)), Is.True, "乗っても Desktop の入力が有効にならない（判定にならない）");
            Assert.That(Flag(WeaponUdon, nameof(Weapon.loaded)), Is.True, "装填されていない（判定にならない）");
            for (int frame = 0; frame < 5; frame++)
            {
                PressDesktopFire(desktop, true);
                yield return null;
            }

            Assert.That(Flag(control, nameof(YakimaTankControlState.fire)), Is.False, "乗る操作で押したボタンを射撃の入力にした");
            Assert.That(FireNumber, Is.EqualTo(0), "乗る操作で押したボタンで撃った");

            PressDesktopFire(desktop, false);
            yield return null;
            PressDesktopFire(desktop, true);
            Assert.That(Flag(control, nameof(YakimaTankControlState.fire)), Is.True, "離してから押したボタンが射撃の入力にならない");
            yield return null;
            yield return null;
            Assert.That(FireNumber, Is.EqualTo(1), "離してから押しても撃たない");
        }

        [UnityTest]
        public IEnumerator 撃つと番号が進み砲口の位置と向きが入ってすぐに送り押し続けても装填ごとに1発ずつ撃つ()
        {
            yield return Place(withPlayer: true);
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.reloadTime = 0.5f));
            yield return PhysicsSeconds(0.5f);
            yield return BoardAndHoldFire(false);
            UdonBehaviour weapon = WeaponUdon;
            int requested = Read<int>(weapon, nameof(Weapon.requestedCount));

            HoldFire(true);
            yield return null;
            yield return null;
            Assert.That(FireNumber, Is.EqualTo(1));
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.False, "撃ったら装填中");
            Assert.That(Read<int>(weapon, nameof(Weapon.requestedCount)), Is.GreaterThan(requested), "撃ったらすぐに送る");
            weapon.OnPreSerialization();
            var muzzle = Read<Transform>(weapon, nameof(Weapon.muzzle));
            Assert.That(Read<int>(weapon, nameof(Weapon.syncFireNumber)), Is.EqualTo(1));
            Assert.That(Vector3.Distance(Read<Vector3>(weapon, nameof(Weapon.syncFirePosition)), muzzle.position), Is.LessThan(0.5f), "砲口の位置");
            Assert.That(Vector3.Angle(Read<Vector3>(weapon, nameof(Weapon.syncFireDirection)), muzzle.forward), Is.LessThan(1f), "砲口の向き");
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(1), "自分の砲弾（命中を数える）");

            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 0.3f)
            {
                yield return null;
            }

            Assert.That(FireNumber, Is.EqualTo(1), "装填の前に撃った");
            while (Time.realtimeSinceStartup - start < 0.8f)
            {
                yield return null;
            }

            Assert.That(FireNumber, Is.EqualTo(2), "押し続けて、装填が終わったら次を撃つ");
        }

        [UnityTest]
        public IEnumerator 受けた発射の番号が変わると見た目の砲弾を1回出し同じ番号と古い時刻と最初の状態では出さない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, WeaponObject);
            yield return null;
            UdonBehaviour weapon = WeaponUdon;
            Vector3 position = _vehicleRoot.transform.position + new Vector3(0f, 2f, 0f);
            float now = Time.realtimeSinceStartup;

            InjectWeapon(weapon, now, 0f, 0f, false, 5, position, Vector3.forward);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(0), "途中参加の最初の状態で過去の発射を出した");

            InjectWeapon(weapon, now + 0.1f, 0f, 0f, false, 6, position, Vector3.forward);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1));
            Assert.That(ActiveShells(_vehicleRoot, false), Is.EqualTo(1), "見た目の砲弾（命中を数えない）");

            InjectWeapon(weapon, now + 0.2f, 0f, 0f, true, 6, position, Vector3.forward);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1), "同じ番号を 2 回受けて出した");

            InjectWeapon(weapon, now + 0.15f, 0f, 0f, false, 7, position, Vector3.forward);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1), "古い時刻の状態で出した");
            Assert.That(Read<int>(weapon, nameof(Weapon.rejectedCount)), Is.EqualTo(1));
        }

        /// <summary>複製の砲塔が、車体の前から上の軸まわりに回っている角度。</summary>
        private static float TurretYaw(GameObject root, UdonBehaviour weapon)
        {
            var turret = Read<Transform>(weapon, nameof(Weapon.turret));
            return Vector3.SignedAngle(root.transform.forward, turret.forward, root.transform.up);
        }

        [UnityTest]
        public IEnumerator Startの前に届いた砲塔の角度と装填と発射の番号をStartの後に使い過去の発射は出さず次の新しい発射だけを1回出す()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour weapon = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Weapon));
            Vector3 position = clone.transform.position + new Vector3(0f, 2f, 0f);
            Vector3 direction = Quaternion.Euler(-5f, 30f, 0f) * Vector3.forward;
            float now = Time.realtimeSinceStartup;

            InjectWeapon(weapon, now, 30f, 5f, false, 7, position, direction);
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(0f), "Start の前に角度を変えた");

            yield return StartClone();
            string observed = $"（左右 {Read<float>(weapon, nameof(Weapon.yaw)):F2}・上下 {Read<float>(weapon, nameof(Weapon.pitch)):F2}・" +
                              $"砲塔 {TurretYaw(clone, weapon):F2}・装填 {Flag(weapon, nameof(Weapon.loaded))}・番号 {Read<int>(weapon, nameof(Weapon.fireNumber))}・" +
                              $"出した発射 {Read<int>(weapon, nameof(Weapon.shownFires))}・見た目の砲弾 {ActiveShells(clone, false)}）";
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(0), "途中参加で過去の発射を出した" + observed);
            Assert.That(ActiveShells(clone, false), Is.EqualTo(0), "途中参加で過去の砲弾が飛んでいる" + observed);
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(30f).Within(0.01f), "Start の前に届いた左右の角度" + observed);
            Assert.That(Read<float>(weapon, nameof(Weapon.pitch)), Is.EqualTo(5f).Within(0.01f), "Start の前に届いた上下の角度" + observed);
            Assert.That(TurretYaw(clone, weapon), Is.EqualTo(30f).Within(0.5f), "砲塔が届いた角度を向いていない" + observed);
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.False, "Start の前に届いた装填中" + observed);
            Assert.That(Read<int>(weapon, nameof(Weapon.fireNumber)), Is.EqualTo(7), "Start の前に届いた発射の番号" + observed);

            InjectWeapon(weapon, now + 0.1f, 30f, 5f, true, 7, position, direction);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(0), "同じ番号の送り直しで過去の発射を出した");
            InjectWeapon(weapon, now + 0.1f, 30f, 5f, false, 8, position, direction);
            InjectWeapon(weapon, now + 0.05f, 30f, 5f, false, 9, position, direction);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(0), "同じ時刻か古い時刻の状態で出した");

            InjectWeapon(weapon, now + 0.2f, 30f, 5f, false, 8, position, direction);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1), "新しい発射を出さない");
            Assert.That(ActiveShells(clone, false), Is.EqualTo(1), "新しい発射の見た目の砲弾（命中を数えない）");
            InjectWeapon(weapon, now + 0.3f, 30f, 5f, false, 8, position, direction);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1), "同じ番号を 2 回受けて出した");
        }

        [UnityTest]
        public IEnumerator Startの前に届いた状態が複数なら送った時刻が最新の有効な状態を使いその番号の送り直しで発射を出さない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour weapon = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Weapon));
            Vector3 position = clone.transform.position + new Vector3(0f, 2f, 0f);
            float now = Time.realtimeSinceStartup;

            InjectWeapon(weapon, now, 30f, 5f, true, 8, position, Vector3.forward);
            InjectWeapon(weapon, now - 0.1f, -40f, 0f, false, 7, position, Vector3.forward);
            InjectWeapon(weapon, now + 0.1f, 60f, 90f, false, 9, position, Vector3.forward);

            yield return StartClone();
            string observed = $"（左右 {Read<float>(weapon, nameof(Weapon.yaw)):F2}・上下 {Read<float>(weapon, nameof(Weapon.pitch)):F2}・" +
                              $"装填 {Flag(weapon, nameof(Weapon.loaded))}・番号 {Read<int>(weapon, nameof(Weapon.fireNumber))}）";
            Assert.That(Read<int>(weapon, nameof(Weapon.fireNumber)), Is.EqualTo(8), "最新の有効な状態の番号でない" + observed);
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(30f).Within(0.01f), "最新の有効な状態の角度でない" + observed);
            Assert.That(Read<float>(weapon, nameof(Weapon.pitch)), Is.EqualTo(5f).Within(0.01f), observed);
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.True, observed);

            InjectWeapon(weapon, now + 0.2f, 30f, 5f, true, 8, position, Vector3.forward);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(0), "Start の前に届いた番号の送り直しで過去の発射を出した");
            Assert.That(ActiveShells(clone, false), Is.EqualTo(0));
        }

        [UnityTest]
        public IEnumerator Startの前にほかの人の状態が届いてもStartで自分が武器のオーナーなら角度も砲弾も変えず後で所有権を渡しても使わない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour weapon = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Weapon));
            Vector3 position = clone.transform.position + new Vector3(0f, 2f, 0f);
            InjectWeapon(weapon, Time.realtimeSinceStartup, 30f, 5f, false, 7, position, Vector3.forward);
            Session.SetOwner(Networking.LocalPlayer, clone);
            Session.SetOwner(Networking.LocalPlayer, weapon.gameObject);

            yield return StartClone();
            Assert.That(Flag(weapon, nameof(Weapon.isOwnerMode)), Is.True, "自分がオーナー（判定にならない）");
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(0f), "自分がオーナーなのにほかの人の角度にした");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.True);
            Assert.That(Read<int>(weapon, nameof(Weapon.fireNumber)), Is.EqualTo(0));
            Assert.That(ActiveShells(clone, false) + ActiveShells(clone, true), Is.EqualTo(0));

            Session.SetOwner(other, weapon.gameObject);
            yield return null;
            yield return null;
            Assert.That(Flag(weapon, nameof(Weapon.isOwnerMode)), Is.False, "所有権が移っていない（判定にならない）");
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(0f), "捨てた Start の前の角度を後から使った");
            Assert.That(Read<int>(weapon, nameof(Weapon.fireNumber)), Is.EqualTo(0), "捨てた Start の前の番号を後から使った");
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(0));
            Assert.That(ActiveShells(clone, false), Is.EqualTo(0));
        }

        [UnityTest]
        public IEnumerator オーナー以外は受けた角度へ回る速さで寄せる()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, WeaponObject);
            yield return null;
            UdonBehaviour weapon = WeaponUdon;
            float now = Time.realtimeSinceStartup;
            InjectWeapon(weapon, now, 0f, 0f, true, 0, Vector3.zero, Vector3.zero);
            InjectWeapon(weapon, now + 0.1f, 90f, 10f, true, 0, Vector3.zero, Vector3.zero);
            yield return null;
            float early = Read<float>(weapon, nameof(Weapon.yaw));
            Assert.That(early, Is.GreaterThan(0f).And.LessThan(45f), "すぐには置かず、回る速さで寄せる");

            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 4f)
            {
                yield return null;
            }

            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(90f).Within(0.01f));
            Assert.That(Read<float>(weapon, nameof(Weapon.pitch)), Is.EqualTo(10f).Within(0.01f));
            var turret = Read<Transform>(weapon, nameof(Weapon.turret));
            Assert.That(Vector3.SignedAngle(_vehicleRoot.transform.forward, turret.forward, _vehicleRoot.transform.up), Is.EqualTo(90f).Within(0.5f), "砲塔が右へ 90 度");
        }

        [UnityTest]
        public IEnumerator 装填中に武器の所有権が移ると新しいオーナーが数え直し装填済みなら引き継ぐ([Values(false, true)] bool loaded)
        {
            yield return Place(withPlayer: true);
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.reloadTime = 1f));
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, WeaponObject);
            yield return null;
            UdonBehaviour weapon = WeaponUdon;
            InjectWeapon(weapon, Time.realtimeSinceStartup, 0f, 0f, loaded, 3, Vector3.zero, Vector3.forward);

            Session.SetOwner(Networking.LocalPlayer, WeaponObject);
            yield return null;
            Assert.That(Flag(weapon, nameof(Weapon.isOwnerMode)), Is.True);
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.EqualTo(loaded), loaded ? "装填済みを引き継がない" : "装填中なのに装填済み");

            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 0.6f)
            {
                yield return null;
            }

            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.EqualTo(loaded), "装填の時間を最初から数え直していない");
            while (Time.realtimeSinceStartup - start < 1.3f)
            {
                yield return null;
            }

            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.True);
        }

        [UnityTest]
        public IEnumerator 発射の番号は受けた番号と自分が前に撃った番号の大きい方から続ける()
        {
            yield return Place(withPlayer: true);
            yield return BoardAndHoldFire(true);
            yield return null;
            yield return null;
            Assert.That(FireNumber, Is.EqualTo(1), "撃っていない（判定にならない）");
            HoldFire(false);
            yield return Exit();

            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, WeaponObject);
            yield return null;
            UdonBehaviour weapon = WeaponUdon;
            InjectWeapon(weapon, Time.realtimeSinceStartup, 0f, 0f, true, 0, Vector3.zero, Vector3.forward);
            Session.SetOwner(Networking.LocalPlayer, WeaponObject);
            yield return null;

            yield return BoardAndHoldFire(true);
            yield return null;
            yield return null;
            Assert.That(FireNumber, Is.EqualTo(2), "古い番号（0）から引き継いでも、自分の前の番号（1）より大きくする");
            Assert.That(Read<int>(weapon, nameof(Weapon.lastOwnFire)), Is.EqualTo(2));
        }

        private GameObject PlaceTarget(float distance)
        {
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + _vehicleRoot.transform.forward * distance, _vehicleRoot.transform.rotation);
            SpawnRegistry(_vehicleRoot, _other);
            return _other;
        }

        [UnityTest]
        public IEnumerator 自分の砲弾がほかの車両の命中用のトリガーに当たると当たった車両の番号を記録し自分の車両と乗車の判定は通り抜ける()
        {
            yield return Place(withPlayer: true);
            PlaceTarget(20f);
            yield return PhysicsSeconds(1f);
            UdonBehaviour targetSync = YakimaTankRuntimeValues.FindBehaviour(_other, typeof(YakimaTankVehicleSync));
            int targetIndex = Read<int>(targetSync, nameof(YakimaTankVehicleSync.vehicleIndex));
            Assert.That(targetIndex, Is.EqualTo(1), "一覧の番号が知らされていない");
            Assert.That(Read<int>(SyncUdon, nameof(YakimaTankVehicleSync.vehicleIndex)), Is.EqualTo(0));

            yield return BoardAndHoldFire(true);
            float start = Time.realtimeSinceStartup;
            while (Read<int>(WeaponUdon, nameof(Weapon.hitCount)) == 0 && Time.realtimeSinceStartup - start < 2f)
            {
                yield return null;
            }

            Assert.That(FireNumber, Is.GreaterThanOrEqualTo(1), "撃っていない（判定にならない）");
            Assert.That(Read<int>(WeaponUdon, nameof(Weapon.hitCount)), Is.EqualTo(1));
            Assert.That(Read<int>(WeaponUdon, nameof(Weapon.lastHitVehicle)), Is.EqualTo(targetIndex));
        }

        [UnityTest]
        public IEnumerator 砲弾は壁で止まり向こうの車両には当たらない()
        {
            yield return Place(withPlayer: true);
            PlaceTarget(20f);
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Wall";
            wall.transform.position = _vehicleRoot.transform.position + _vehicleRoot.transform.forward * 10f + Vector3.up * 2f;
            wall.transform.rotation = _vehicleRoot.transform.rotation;
            wall.transform.localScale = new Vector3(10f, 4f, 0.5f);
            yield return PhysicsSeconds(1f);

            yield return BoardAndHoldFire(true);
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 1f)
            {
                yield return null;
            }

            Assert.That(FireNumber, Is.GreaterThanOrEqualTo(1), "撃っていない（判定にならない）");
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(0), "砲弾が壁で止まらない");
            Assert.That(Read<int>(WeaponUdon, nameof(Weapon.hitCount)), Is.EqualTo(0), "壁の向こうの車両に当たった");
        }

        [UnityTest]
        public IEnumerator 武器の所有権を失うと飛んでいる自分の砲弾は命中を数えずに消え座っていれば降ろされる()
        {
            yield return Place(withPlayer: true);
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.shellSpeed = 2f));
            PlaceTarget(20f);
            yield return PhysicsSeconds(1f);
            yield return BoardAndHoldFire(true);
            yield return null;
            yield return null;
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(1), "飛んでいる砲弾がない（判定にならない）");

            Session.SetOwner(Session.SpawnRemotePlayer("B"), WeaponObject);
            yield return null;

            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(0), "所有権を失っても自分の砲弾が飛んでいる");
            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.False, "座ったまま武器の所有権が移ったのに降ろされない");
            Assert.That(Read<int>(WeaponUdon, nameof(Weapon.hitCount)), Is.EqualTo(0));
        }

        [UnityTest]
        public IEnumerator 座ったまま砲塔を回すと座席が位置の参照に付いて行き向きは車体のまま()
        {
            yield return Place(withPlayer: true);
            var offset = new Vector3(0.3f, 0f, 0f);
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.seatOffset = offset));
            yield return PhysicsSeconds(1f);
            yield return BoardAndHoldFire(false);
            UdonBehaviour seat = Part(typeof(YakimaTankSeat));
            Vector3 before = seat.transform.position;

            // Desktop：頭を右へ 90 度向けた入力（車体から見た向き）。
            Part(typeof(YakimaTankControlState)).SetProgramVariable(nameof(YakimaTankControlState.turretYawInput), 0.5f);
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 4f)
            {
                yield return null;
            }

            yield return new WaitForEndOfFrame();
            Assert.That(Read<float>(WeaponUdon, nameof(Weapon.yaw)), Is.EqualTo(90f).Within(0.01f), "見た方へ向いていない");
            var anchor = Read<Transform>(seat, nameof(YakimaTankSeat.seatAnchor));
            Vector3 expected = anchor.position + anchor.rotation * offset;
            Assert.That(Vector3.Distance(seat.transform.position, expected), Is.LessThan(1e-3f), "座席が位置の参照に付いて行かない");
            Assert.That(Vector3.Distance(seat.transform.position, before), Is.GreaterThan(0.2f), "ずらした位置が砲塔と一緒に回っていない（判定にならない）");
            Assert.That(Quaternion.Angle(seat.transform.rotation, _vehicleRoot.transform.rotation), Is.LessThan(0.01f), "座席が砲塔と一緒に回った");
            Assert.That(Vector3.Distance(Networking.LocalPlayer.GetPosition(), seat.transform.position), Is.LessThan(0.5f), "座った人が座席に付いて行かない");
        }

        // ---- 発砲の表示（#15 の S4、FX-FIR-01） ----

        private const string FireWorkspaceName = "PlayModeFire";

        /// <summary>発射音の素材の長さ（秒）。装填の 0.5 秒より長くし、次の発射で、鳴っている途中から頭に戻ったのを見分ける。</summary>
        private const float FireClipSeconds = 2f;

        /// <summary>派生のクラスごとに Setup が呼ばれても、同じ実行の中では 1 回だけ生成する。</summary>
        private static bool _fireVehicleGenerated;

        /// <summary>
        /// 閃光・発射音・着弾・破壊の表示の素材を指定した車両を、Play に入る前に生成する（Play 中に U# の Prefab を作ると Udon に値が入らない）。
        /// 製品の試験の車両（<see cref="LoadSettings"/>）は演出の素材を空のまま（FX-OPT-01）にしておくため、別に作る。どの派生のクラスもこの車両で流す。
        /// 閃光の素材は空の GameObject（有効になった回数は試験が <see cref="ActivationRecorder"/> で数える）、発射音は無音の WAV。
        /// 着弾の素材は、子に Play On Awake の 3D の音源（無音の WAV）を持つ空の GameObject（S5）。
        /// 破壊中の素材は、子にループする Play On Awake の音源を、撃破の素材は、子にループしない長めの Play On Awake の音源を持つ空の GameObject（S6）。
        /// </summary>
        private static void GenerateFireVehicle()
        {
            if (_fireVehicleGenerated)
            {
                return;
            }

            var workspace = new TestWorkspace(FireWorkspaceName);
            YakimaTankSetupSettingsV0_8 settings = workspace.CreateSettings(workspace.CreateModel());
            settings.muzzleFlashPrefab = workspace.CreateEffectPrefab("MuzzleFlash");
            settings.fireClip = workspace.CreateAudioClip("Fire", FireClipSeconds);
            AudioClip impactClip = workspace.CreateAudioClip("ImpactSound", ImpactClipSeconds);
            settings.impactEffectPrefab = workspace.CreateEffectPrefab("Impact", withSound: true,
                edit: root => root.GetComponentInChildren<AudioSource>().clip = impactClip);
            AudioClip smokeClip = workspace.CreateAudioClip("SmokeSound", 1f);
            settings.destroyedEffectPrefab = workspace.CreateEffectPrefab("Destroyed", withSound: true, edit: root =>
            {
                AudioSource sound = root.GetComponentInChildren<AudioSource>();
                sound.clip = smokeClip;
                sound.loop = true;
            });
            AudioClip burstClip = workspace.CreateAudioClip("BurstSound", BurstClipSeconds);
            settings.destroyedBurstPrefab = workspace.CreateEffectPrefab("Burst", withSound: true,
                edit: root => root.GetComponentInChildren<AudioSource>().clip = burstClip);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            SetupResult result = YakimaTankSetupService.Generate(settings);
            if (!result.Succeeded)
            {
                throw new System.InvalidOperationException("発砲の試験の車両を生成できません: " + result.Error);
            }

            _fireVehicleGenerated = true;
        }

        private static void DisposeFireVehicle()
        {
            new TestWorkspace(FireWorkspaceName).Dispose();
            _fireVehicleGenerated = false;
        }

        private static YakimaTankSetupSettingsV0_8 FireSettings()
        {
            string path = new TestWorkspace(FireWorkspaceName).Folder + "/Settings.asset";
            var settings = AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(path);
            Assert.That(settings, Is.Not.Null, "発砲の試験の車両の設定がない（Setup で生成していない）: " + path);
            return settings;
        }

        /// <summary>
        /// 置いた車両の、生成が演出の Udon に渡した発砲の演出（置き場所の FireEffects・閃光・発射音の音源）。閃光には有効化の記録を付ける。
        /// </summary>
        private (Transform Place, ActivationRecorder Flash, AudioSource Sound) FireEffectsOf()
        {
            UdonBehaviour effects = EffectsUdon;
            var place = Read<Transform>(effects, nameof(Effects.fireEffects));
            var flash = Read<GameObject>(effects, nameof(Effects.muzzleFlash));
            var sound = Read<AudioSource>(effects, nameof(Effects.fireSource));
            Assert.That(place != null && flash != null && sound != null, Is.True, "生成が発砲の演出を渡していない（判定にならない）");
            Assert.That(flash.activeSelf, Is.False, "閃光が最初から有効");
            Assert.That(sound.isPlaying, Is.False, "発射音が最初から鳴っている");
            return (place, flash.AddComponent<ActivationRecorder>(), sound);
        }

        /// <summary>
        /// 発射音の音源が頭から鳴り始めた回数。止まっていた音源が鳴る、または鳴っている途中で再生位置が戻ったら 1 回と数える。
        /// 音源の Play を数える口はないので、再生位置を読む。<see cref="Poll"/> は、音源が変わり得る所（フレームを待った後・受信を入れた後）ごとに呼ぶ。
        /// </summary>
        private sealed class SoundStarts
        {
            private readonly AudioSource _source;
            private bool _playing;
            private float _seconds;

            public SoundStarts(AudioSource source)
            {
                _source = source;
                _playing = source.isPlaying;
                _seconds = source.time;
            }

            public int Count { get; private set; }

            public void Poll()
            {
                bool playing = _source.isPlaying;
                float seconds = _source.time;
                if (playing && (!_playing || seconds < _seconds))
                {
                    Count++;
                }

                _playing = playing;
                _seconds = seconds;
            }
        }

        /// <summary>seconds 秒（実時間）、フレームごとに発射音を読む。</summary>
        private static IEnumerator PollSound(SoundStarts starts, float seconds)
        {
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < seconds)
            {
                yield return null;
                starts.Poll();
            }
        }

        private static void AssertFireShown(ActivationRecorder flash, SoundStarts starts, int expected, string step)
        {
            Assert.That(flash.Count, Is.EqualTo(expected), step + "：閃光を有効にした回数（累計）");
            Assert.That(starts.Count, Is.EqualTo(expected), step + "：発射音を頭から鳴らした回数（累計）");
        }

        /// <summary>閃光が有効になった瞬間の姿勢と、発射音の音源の位置が、発射の位置と向きか。</summary>
        private static void AssertFirePose(ActivationRecorder flash, AudioSource sound, Vector3 position, Vector3 direction, string step)
        {
            Assert.That(Vector3.Distance(flash.Position, position), Is.LessThan(1e-3f), step + "：閃光が発射の位置で有効にならない");
            Assert.That(Vector3.Angle(flash.Forward, direction), Is.LessThan(0.1f), step + "：閃光が発射の向きで有効にならない");
            Assert.That(Vector3.Distance(sound.transform.position, position), Is.LessThan(1e-3f), step + "：発射音が発射の位置で鳴らない");
        }

        [UnityTest]
        public IEnumerator 撃つと砲弾を起動した発射ごとに閃光と発射音を発射の姿勢で1回ずつ出し押し続けても装填ごとに1回だけ出す()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.reloadTime = 0.5f));
            yield return PhysicsSeconds(0.5f);
            yield return BoardAndHoldFire(false);
            UdonBehaviour weapon = WeaponUdon;
            (Transform place, ActivationRecorder flash, AudioSource sound) = FireEffectsOf();
            var starts = new SoundStarts(sound);

            HoldFire(true);
            float deadline = Time.realtimeSinceStartup + 1f;
            while (FireNumber == 0 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                starts.Poll();
            }

            Assert.That(FireNumber, Is.EqualTo(1), "撃っていない（判定にならない）");
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(1), "砲弾を起動していない（判定にならない）");
            AssertFireShown(flash, starts, 1, "1 発目");
            Vector3 firePosition = Read<Vector3>(weapon, nameof(Weapon.firePosition));
            Vector3 fireDirection = Read<Vector3>(weapon, nameof(Weapon.fireDirection));
            AssertFirePose(flash, sound, firePosition, fireDirection, "1 発目");
            Assert.That(Vector3.Distance(place.position, firePosition), Is.LessThan(1e-3f), "発砲の演出の置き場所が発射の位置にない");

            float start = Time.realtimeSinceStartup;
            yield return PollSound(starts, 0.3f);
            Assert.That(FireNumber, Is.EqualTo(1), "装填の前に撃った（判定にならない）");
            AssertFireShown(flash, starts, 1, "押し続けて装填の前");
            Assert.That(sound.time, Is.GreaterThan(0.1f), "発射音の再生が進んでいない（頭から鳴らし直したかを判定できない）");

            yield return PollSound(starts, 0.8f - (Time.realtimeSinceStartup - start));
            Assert.That(FireNumber, Is.EqualTo(2), "押し続けて、装填が終わっても次を撃たない（判定にならない）");
            AssertFireShown(flash, starts, 2, "押し続けて装填の後（鳴っている途中でも頭から鳴らし直す）");
            Debug.Log($"[S4] 操縦側：押し続けて 2 発（装填 0.5 秒）。閃光の有効化 {flash.Count} 回・発射音の頭出し {starts.Count} 回。");
        }

        [UnityTest]
        public IEnumerator 受けた発射では初回と同じ番号と古い時刻では閃光と発射音を出さず新しい時刻の違う番号なら飛んでも小さくても受けた姿勢で1回ずつ出す()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            Session.SetOwner(Session.SpawnRemotePlayer("B"), WeaponObject);
            yield return null;
            UdonBehaviour weapon = WeaponUdon;
            (Transform place, ActivationRecorder flash, AudioSource sound) = FireEffectsOf();
            var starts = new SoundStarts(sound);
            var muzzle = Read<Transform>(weapon, nameof(Weapon.muzzle));
            Vector3 muzzleLocalPosition = muzzle.localPosition;
            Quaternion muzzleLocalRotation = muzzle.localRotation;
            var counts = new int[6];
            float now = Time.realtimeSinceStartup;

            // 観戦側の砲口から、わざとずらした発射の姿勢。今の砲口から算出し直していれば、ここで分かる。
            // 向きの長さは 0.9（受ける範囲の内）。正規化して使うことも見る。
            Vector3 position = muzzle.position + new Vector3(0.6f, 0.8f, -0.4f);
            Vector3 direction = Quaternion.Euler(-8f, 25f, 0f) * muzzle.forward * 0.9f;
            Assert.That(Vector3.Distance(muzzle.position, position), Is.GreaterThan(0.5f), "砲口と離れていない（判定にならない）");
            Assert.That(Vector3.Angle(muzzle.forward, direction), Is.GreaterThan(10f), "砲口と向きが違わない（判定にならない）");

            InjectWeapon(weapon, now, 0f, 0f, false, 7, position, direction);
            starts.Poll();
            AssertFireShown(flash, starts, 0, "初回の 7");
            counts[0] = flash.Count;

            InjectWeapon(weapon, now + 0.1f, 0f, 0f, true, 7, position, direction);
            starts.Poll();
            AssertFireShown(flash, starts, 0, "同じ 7");
            counts[1] = flash.Count;

            InjectWeapon(weapon, now + 0.2f, 0f, 0f, false, 10, position, direction);
            starts.Poll();
            AssertFireShown(flash, starts, 1, "新しい時刻の 10（番号が 2 以上飛んでも 1 回）");
            counts[2] = flash.Count;
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1), "砲弾を出していない（判定にならない）");
            Assert.That(ActiveShells(_vehicleRoot, false), Is.EqualTo(1), "見た目の砲弾を起動していない（判定にならない）");
            AssertFirePose(flash, sound, position, direction, "新しい時刻の 10");
            Assert.That(Vector3.Distance(place.position, position), Is.LessThan(1e-3f), "発砲の演出の置き場所が受けた位置にない");
            Assert.That(muzzle.localPosition, Is.EqualTo(muzzleLocalPosition), "ゲーム用の砲口を動かした");
            Assert.That(muzzle.localRotation, Is.EqualTo(muzzleLocalRotation), "ゲーム用の砲口を回した");

            yield return PollSound(starts, 0.2f);
            Assert.That(sound.time, Is.GreaterThan(0.1f), "発射音の再生が進んでいない（頭から鳴らし直したかを判定できない）");
            InjectWeapon(weapon, now + 0.15f, 0f, 0f, false, 11, position, direction);
            starts.Poll();
            AssertFireShown(flash, starts, 1, "古い時刻の 11");
            counts[3] = flash.Count;
            Assert.That(Read<int>(weapon, nameof(Weapon.rejectedCount)), Is.EqualTo(1), "古い時刻を受けた（判定にならない）");

            // 別の人へ所有権が移り、新しい時刻で番号が小さくなった。既存の「番号が違えば出す」の判定に従って 1 回。
            Session.SetOwner(Session.SpawnRemotePlayer("C"), WeaponObject);
            yield return null;
            starts.Poll();
            Assert.That(sound.time, Is.GreaterThan(0.1f), "発射音の再生が進んでいない（頭から鳴らし直したかを判定できない）");
            Vector3 otherPosition = muzzle.position + new Vector3(-0.5f, 0.5f, 0.3f);
            Vector3 otherDirection = Quaternion.Euler(5f, -20f, 0f) * muzzle.forward;
            InjectWeapon(weapon, now + 0.3f, 0f, 0f, false, 2, otherPosition, otherDirection);
            starts.Poll();
            AssertFireShown(flash, starts, 2, "別の所有者の新しい時刻の 2");
            counts[4] = flash.Count;
            AssertFirePose(flash, sound, otherPosition, otherDirection, "別の所有者の新しい時刻の 2");
            Assert.That(muzzle.localPosition, Is.EqualTo(muzzleLocalPosition), "ゲーム用の砲口を動かした");
            Assert.That(muzzle.localRotation, Is.EqualTo(muzzleLocalRotation), "ゲーム用の砲口を回した");

            InjectWeapon(weapon, now + 0.4f, 0f, 0f, true, 2, otherPosition, otherDirection);
            starts.Poll();
            AssertFireShown(flash, starts, 2, "同じ 2 の送り直し");
            counts[5] = flash.Count;
            Debug.Log($"[S4] 受信側：初回 7 → 同じ 7 → 新しい時刻の 10 → 古い時刻の 11 → 別の所有者の新しい時刻の 2 → 同じ 2。閃光の有効化（累計）{string.Join("/", counts)}、" +
                      $"発射音の頭出し（累計）{starts.Count}。");
        }

        [UnityTest]
        public IEnumerator 砲弾を起動できない発射では自分の発射でも受けた発射でも閃光と発射音を出さない()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            UdonBehaviour weapon = WeaponUdon;
            (_, ActivationRecorder flash, AudioSource sound) = FireEffectsOf();
            var starts = new SoundStarts(sound);
            System.Type shellType = Read<System.Array>(weapon, nameof(Weapon.shells)).GetType().GetElementType();

            // 自分の発射：砲弾の配列が空。撃って番号は進むが、砲弾は起動しない。
            weapon.SetProgramVariable(nameof(Weapon.shells), System.Array.CreateInstance(shellType, 0));
            yield return BoardAndHoldFire(true);
            float deadline = Time.realtimeSinceStartup + 1f;
            while (FireNumber == 0 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                starts.Poll();
            }

            yield return PollSound(starts, 0.2f);
            Assert.That(FireNumber, Is.EqualTo(1), "撃っていない（判定にならない）");
            AssertFireShown(flash, starts, 0, "砲弾の配列が空の自分の発射");
            HoldFire(false);
            yield return Exit();

            // 受けた発射：砲弾の要素が null。番号が変わって出す判定は通るが、砲弾は起動しない。
            weapon.SetProgramVariable(nameof(Weapon.shells), System.Array.CreateInstance(shellType, 2));
            Session.SetOwner(Session.SpawnRemotePlayer("B"), WeaponObject);
            yield return null;
            Vector3 position = Read<Transform>(weapon, nameof(Weapon.muzzle)).position;
            float now = Time.realtimeSinceStartup;
            InjectWeapon(weapon, now, 0f, 0f, false, 5, position, Vector3.forward);
            InjectWeapon(weapon, now + 0.1f, 0f, 0f, false, 6, position, Vector3.forward);
            starts.Poll();
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(1), "新しい発射を出す判定を通っていない（判定にならない）");
            AssertFireShown(flash, starts, 0, "砲弾の要素が null の受けた発射");
            Assert.That(sound.isPlaying, Is.False, "発射音が鳴っている");
            Debug.Log($"[S4] 起動できない弾：自分の発射 1 発・受けた発射 1 発。閃光の有効化 {flash.Count} 回・発射音の頭出し {starts.Count} 回。");
        }

        // ---- 着弾の表示（#15 の S5、FX-IMP-01・FX-PFB-01） ----

        /// <summary>着弾音の素材の長さ（秒）。試験の間は鳴り終わらないようにし、鳴っている途中で頭に戻ったのと、鳴っている音源の位置を見分ける。</summary>
        private const float ImpactClipSeconds = 5f;

        /// <summary>置いた車両の着弾の容器とスロット。スロットごとに、有効になった回数と姿勢を記録し、着弾音の頭出しを数える。</summary>
        private sealed class ImpactProbe
        {
            public Transform Container;
            public GameObject[] Slots;
            public ActivationRecorder[] Recorders;
            public AudioSource[] Sounds;
            public SoundStarts[] Starts;

            public void Poll()
            {
                foreach (SoundStarts starts in Starts)
                {
                    starts.Poll();
                }
            }
        }

        /// <summary>
        /// 置いた車両の、生成が演出の Udon に渡した着弾の容器とスロット（砲弾と同じ 2 つ）。Start で容器が車両から外れ、スロットがどれも無効であること。
        /// </summary>
        private ImpactProbe ImpactsOf()
        {
            UdonBehaviour effects = EffectsUdon;
            var container = Read<Transform>(effects, nameof(Effects.impactContainer));
            var slots = Read<GameObject[]>(effects, nameof(Effects.impactSlots));
            int shells = Read<System.Array>(WeaponUdon, nameof(Weapon.shells)).Length;
            Assert.That(container != null && slots != null && slots.Length == shells && slots.All(s => s != null), Is.True,
                "生成が着弾の容器とスロット（砲弾と同じ数）を渡していない（判定にならない）");
            Assert.That(slots, Has.Length.EqualTo(2), "スロットが 2 つではない（N+1 回目の組み立てが合わない）");
            Assert.That(container.parent, Is.Null, "Start で着弾の容器を車両から外していない");
            Assert.That(slots.Any(s => s.activeSelf), Is.False, "着弾のスロットが最初から有効");
            AudioSource[] sounds = slots.Select(s => s.GetComponentInChildren<AudioSource>(true)).ToArray();
            Assert.That(sounds.All(s => s != null && s.clip != null), Is.True, "着弾の素材に音源がない（判定にならない）");
            return new ImpactProbe
            {
                Container = container,
                Slots = slots,
                Recorders = slots.Select(s => s.AddComponent<ActivationRecorder>()).ToArray(),
                Sounds = sounds,
                Starts = sounds.Select(s => new SoundStarts(s)).ToArray(),
            };
        }

        /// <summary>この車両の、発射の番号 number の砲弾。止まった直後は、採った当たりの点にある。</summary>
        private UdonBehaviour ShellOf(int number)
        {
            UdonBehaviour shell = _vehicleRoot.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditor.UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankShell))
                .FirstOrDefault(b => Read<int>(b, nameof(YakimaTankShell.fireNumber)) == number);
            Assert.That(shell, Is.Not.Null, $"発射の番号 {number} の砲弾がない（判定にならない）");
            return shell;
        }

        private static Collider[] HitboxesOf(GameObject root)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditor.UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankHitbox))
                .Select(b => b.GetComponent<Collider>())
                .ToArray();
        }

        /// <summary>読み込んでいるシーンの着弾の容器の数（無効の物も）。外した容器は車両の外にあるので、車両の数とは別に数える。</summary>
        private static int ImpactContainers()
        {
            return Object.FindObjectsOfType<Transform>(true).Count(t => t.name == YakimaTankSetupService.ImpactsName);
        }

        /// <summary>seconds 秒（実時間）、フレームごとに着弾音を読む。</summary>
        private static IEnumerator PollImpacts(ImpactProbe probe, float seconds)
        {
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < seconds)
            {
                yield return null;
                probe.Poll();
            }
        }

        /// <summary>受けた発射を 1 発入れ、砲弾が止まるか寿命で消えるまで、フレームごとに着弾音を読みながら待つ。</summary>
        private IEnumerator ShootReceived(ImpactProbe probe, float sendTime, int number, Vector3 position, Vector3 direction)
        {
            UdonBehaviour weapon = WeaponUdon;
            int shown = Read<int>(weapon, nameof(Weapon.shownFires));
            InjectWeapon(weapon, sendTime, 0f, 0f, false, number, position, direction);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(shown + 1), $"受けた発射 {number} で砲弾を出していない（判定にならない）");
            float deadline = Time.realtimeSinceStartup + 3f;
            while (ActiveShells(_vehicleRoot, false) > 0 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                probe.Poll();
            }

            Assert.That(ActiveShells(_vehicleRoot, false), Is.EqualTo(0), $"受けた発射 {number} の砲弾が止まらない（判定にならない）");
        }

        /// <summary>押し続けている射撃で、発射の番号 number の自分の砲弾が止まるまで、フレームごとに着弾音を読みながら待つ。</summary>
        private IEnumerator WaitOwnShot(ImpactProbe probe, int number)
        {
            float deadline = Time.realtimeSinceStartup + 2f;
            while ((FireNumber < number || ActiveShells(_vehicleRoot, true) > 0) && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                probe.Poll();
            }

            Assert.That(FireNumber, Is.EqualTo(number), "撃った数が違う（判定にならない）");
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(0), "自分の砲弾が止まらない（判定にならない）");
        }

        /// <summary>
        /// 着弾が、スロット slot を、採った当たりの点（止まった砲弾の位置 point）で上（+Y）を法線に向けて有効にし、その音源をその点で鳴らしたか。
        /// 点が surfaces のどれかの上にあることも見る。counts は、スロットごとの有効化と着弾音の頭出しの回数（累計）。
        /// 止まった砲弾は車両の子なので、読むまでに車両のわずかな揺れで動き得る。点の比べは 1 mm まで許す。
        /// </summary>
        private static void AssertImpact(ImpactProbe probe, int[] counts, int slot, Vector3 point, Vector3 normal, string step, params Collider[] surfaces)
        {
            AssertImpactCounts(probe, counts, step);
            ActivationRecorder recorder = probe.Recorders[slot];
            Assert.That(Vector3.Distance(recorder.Position, point), Is.LessThan(1e-3f), step + "：採った当たりの点で有効にならない");
            Assert.That(surfaces.Min(c => Vector3.Distance(c.ClosestPoint(point), point)), Is.LessThan(1e-3f), step + "：当たるはずの物の上で止まっていない（判定にならない）");
            Assert.That(Vector3.Angle(recorder.Up, normal), Is.LessThan(0.5f), step + "：上が当たった面の法線を向いていない");
            Assert.That(Vector3.Distance(probe.Sounds[slot].transform.position, recorder.Position), Is.LessThan(1e-4f), step + "：着弾音が着弾点で鳴らない");
            Assert.That(probe.Sounds[slot].isPlaying, Is.True, step + "：着弾音が鳴っていない");
        }

        private static void AssertImpactCounts(ImpactProbe probe, int[] counts, string step)
        {
            probe.Poll();
            Assert.That(probe.Recorders.Select(r => r.Count), Is.EqualTo(counts), step + "：スロットごとの有効化の回数（累計）");
            Assert.That(probe.Starts.Select(s => s.Count), Is.EqualTo(counts), step + "：スロットごとの着弾音の頭出しの回数（累計）");
        }

        private static Collider Block(string name, Vector3 position, Vector3 scale, bool trigger)
        {
            GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.name = name;
            block.transform.position = position;
            block.transform.localScale = scale;
            var collider = block.GetComponent<Collider>();
            collider.isTrigger = trigger;
            return collider;
        }

        [UnityTest]
        public IEnumerator 受けた発射の砲弾は壁と水面のコライダーと床で止まった点と法線に着弾を1回ずつ出し通常のトリガーと表示だけの水面は通り抜け寿命切れでは出さずN足す1回目は先頭のスロットだけを使い直す()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.shellLifetime = 0.5f));

            // 車両から離れた所（z = -40）に置く。受けた発射は位置と向きを決めて撃てる。
            Collider wall = Block("Wall", new Vector3(0f, 2f, -40f), new Vector3(0.5f, 4f, 4f), false);
            Block("Trigger", new Vector3(-10f, 2f, -40f), new Vector3(1f, 4f, 4f), true);
            Collider water = Block("Water", new Vector3(20f, 0.9f, -40f), new Vector3(6f, 0.2f, 6f), false);
            GameObject shownWater = GameObject.CreatePrimitive(PrimitiveType.Quad);
            shownWater.name = "ShownWater";
            Object.Destroy(shownWater.GetComponent<Collider>());
            shownWater.transform.SetPositionAndRotation(new Vector3(40f, 1f, -40f), Quaternion.Euler(90f, 0f, 0f));
            shownWater.transform.localScale = new Vector3(6f, 6f, 1f);
            Collider floor = GameObject.Find("Floor").GetComponent<Collider>();
            yield return PhysicsSeconds(0.5f);

            Session.SetOwner(Session.SpawnRemotePlayer("B"), WeaponObject);
            yield return null;
            ImpactProbe probe = ImpactsOf();
            UdonBehaviour weapon = WeaponUdon;
            float now = Time.realtimeSinceStartup;
            InjectWeapon(weapon, now, 0f, 0f, true, 1, Vector3.zero, Vector3.forward);
            Assert.That(Read<int>(weapon, nameof(Weapon.shownFires)), Is.EqualTo(0), "最初の状態で砲弾を出した（判定にならない）");

            // 1 回目：通常のトリガー（命中用でない）を通り抜け、奥の壁の面で止まる。
            yield return ShootReceived(probe, now + 0.1f, 2, new Vector3(-20f, 2f, -40f), Vector3.right);
            AssertImpact(probe, new[] { 1, 0 }, 0, ShellOf(2).transform.position, Vector3.left, "通常のトリガーの奥の壁", wall);

            // 2 回目：水面のコライダー（トリガーでない）の上面で止まる。
            yield return ShootReceived(probe, now + 0.2f, 3, new Vector3(20f, 6f, -40f), new Vector3(0.2f, -1f, 0.1f).normalized);
            AssertImpact(probe, new[] { 1, 1 }, 1, ShellOf(3).transform.position, Vector3.up, "水面のコライダー", water);
            Vector3 waterPoint = probe.Recorders[1].Position;
            Assert.That(waterPoint.y, Is.EqualTo(1f).Within(1e-3f), "水面の上面で止まっていない");

            // 3 回目（N+1 回目）：表示だけの水面（コライダーなし）を通り抜けて床で止まり、先頭のスロットだけを使い直す。
            yield return PollImpacts(probe, 0.2f);
            Assert.That(probe.Sounds[0].time, Is.GreaterThan(0.1f), "着弾音の再生が進んでいない（頭から鳴らし直したかを判定できない）");
            yield return ShootReceived(probe, now + 0.3f, 4, new Vector3(40f, 6f, -40f), new Vector3(-0.1f, -1f, 0.2f).normalized);
            AssertImpact(probe, new[] { 2, 1 }, 0, ShellOf(4).transform.position, Vector3.up, "表示だけの水面の下の床（N+1 回目）", floor);
            Assert.That(probe.Recorders[0].Position.y, Is.EqualTo(0f).Within(1e-3f), "表示だけの水面を通り抜けていない");
            Assert.That(Vector3.Distance(probe.Slots[1].transform.position, waterPoint), Is.LessThan(1e-4f), "使い直していないスロットが動いた");
            Assert.That(Vector3.Distance(probe.Sounds[1].transform.position, waterPoint), Is.LessThan(1e-4f), "使い直していないスロットの音が動いた");
            Assert.That(probe.Sounds[1].isPlaying, Is.True, "使い直していないスロットの音が止まった");

            // 寿命切れ：何にも当たらない上へ撃つ。止まっても着弾は出さない。
            yield return ShootReceived(probe, now + 0.4f, 5, new Vector3(0f, 5f, -60f), new Vector3(0f, 0.8f, -0.6f));
            Assert.That(Read<float>(ShellOf(5), nameof(YakimaTankShell.age)), Is.GreaterThanOrEqualTo(0.5f), "寿命で消えていない（判定にならない）");
            yield return PollImpacts(probe, 0.1f);
            AssertImpactCounts(probe, new[] { 2, 1 }, "寿命切れ");
            Assert.That(Read<int>(weapon, nameof(Weapon.hitCount)), Is.EqualTo(0), "数えない砲弾で命中を数えた");
            Assert.That(Read<int>(weapon, nameof(Weapon.sentHits)), Is.EqualTo(0), "数えない砲弾で申告した");
            Debug.Log($"[S5] 受けた発射：トリガーの奥の壁 → 水面のコライダー → 表示だけの水面の下の床 → 寿命切れ。スロットごとの有効化 {string.Join("/", probe.Recorders.Select(r => r.Count))}、" +
                      $"着弾音の頭出し {string.Join("/", probe.Starts.Select(s => s.Count))}。");
        }

        [UnityTest]
        public IEnumerator 自分の砲弾は壁の奥の車両に当たらず壁で着弾を出し壁を除くとほかの車両の命中用のトリガーで着弾と申告を1回ずつ出す()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.reloadTime = 0.5f));
            PlaceTarget(20f);
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Wall";
            wall.transform.position = _vehicleRoot.transform.position + _vehicleRoot.transform.forward * 10f + Vector3.up * 2f;
            wall.transform.rotation = _vehicleRoot.transform.rotation;
            wall.transform.localScale = new Vector3(10f, 4f, 0.5f);
            yield return PhysicsSeconds(1f);
            ImpactProbe probe = ImpactsOf();
            UdonBehaviour weapon = WeaponUdon;
            Collider[] targets = HitboxesOf(_other);

            yield return BoardAndHoldFire(true);
            yield return WaitOwnShot(probe, 1);
            HoldFire(false);
            AssertImpact(probe, new[] { 1, 0 }, 0, ShellOf(1).transform.position, -wall.transform.forward, "壁", wall.GetComponent<Collider>());
            Assert.That(Read<int>(weapon, nameof(Weapon.hitCount)), Is.EqualTo(0), "壁の奥の車両に当たった");
            Assert.That(Read<int>(weapon, nameof(Weapon.sentHits)), Is.EqualTo(0), "壁で申告した");

            Object.Destroy(wall);
            yield return PollImpacts(probe, 0.6f);
            HoldFire(true);
            yield return WaitOwnShot(probe, 2);
            HoldFire(false);
            AssertImpact(probe, new[] { 1, 1 }, 1, ShellOf(2).transform.position, -_other.transform.forward, "ほかの車両の命中用のトリガー", targets);
            Assert.That(Read<int>(weapon, nameof(Weapon.hitCount)), Is.EqualTo(1), "ほかの車両に当たっていない");
            Assert.That(Read<int>(weapon, nameof(Weapon.sentHits)), Is.EqualTo(1), "申告が 1 回ではない");
            Debug.Log($"[S5] 自分の発射：壁 → 壁を除いてほかの車両。スロットごとの有効化 {string.Join("/", probe.Recorders.Select(r => r.Count))}、" +
                      $"命中 {Read<int>(weapon, nameof(Weapon.hitCount))}・申告 {Read<int>(weapon, nameof(Weapon.sentHits))}。");
        }

        [UnityTest]
        public IEnumerator 受けた発射の砲弾はほかの車両に当たると着弾を出しても申告せず着弾は撃った車両と当たった車両が走っても着弾点に残る()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            PlaceTarget(20f);
            yield return PhysicsSeconds(1f);
            Session.SetOwner(Session.SpawnRemotePlayer("B"), WeaponObject);
            yield return null;
            ImpactProbe probe = ImpactsOf();
            UdonBehaviour weapon = WeaponUdon;
            Collider[] targets = HitboxesOf(_other);
            var muzzle = Read<Transform>(weapon, nameof(Weapon.muzzle));
            Vector3 position = muzzle.position;
            Vector3 direction = muzzle.forward;
            float now = Time.realtimeSinceStartup;
            InjectWeapon(weapon, now, 0f, 0f, true, 1, position, direction);

            yield return ShootReceived(probe, now + 0.1f, 2, position, direction);
            AssertImpact(probe, new[] { 1, 0 }, 0, ShellOf(2).transform.position, -_other.transform.forward, "受けた発射の砲弾がほかの車両の命中用のトリガーに", targets);
            Vector3 point = probe.Recorders[0].Position;
            Assert.That(Read<int>(weapon, nameof(Weapon.hitCount)), Is.EqualTo(0), "数えない砲弾で命中を数えた");
            Assert.That(Read<int>(weapon, nameof(Weapon.sentHits)), Is.EqualTo(0), "数えない砲弾で申告した");

            Transform slot = probe.Slots[0].transform;
            Quaternion rotation = slot.rotation;
            Vector3 containerPosition = probe.Container.position;
            Vector3 shooterStart = _vehicleRoot.transform.position;
            Quaternion shooterRotation = _vehicleRoot.transform.rotation;
            Vector3 targetStart = _other.transform.position;
            Quaternion targetRotation = _other.transform.rotation;

            // 撃った車両と当たった車両を、どちらも曲がりながら走らせる。
            SetInput(1f, 0.5f, 0f);
            UdonBehaviour target = YakimaTankRuntimeValues.FindVehicle(_other);
            target.SetProgramVariable(nameof(YakimaTankVehicle.throttleInput), 1f);
            target.SetProgramVariable(nameof(YakimaTankVehicle.steerInput), -0.5f);
            yield return PollImpacts(probe, 2f);

            Assert.That(Vector3.Distance(_vehicleRoot.transform.position, shooterStart), Is.GreaterThan(0.5f), "撃った車両が動いていない（判定にならない）");
            Assert.That(Quaternion.Angle(_vehicleRoot.transform.rotation, shooterRotation), Is.GreaterThan(5f), "撃った車両が回っていない（判定にならない）");
            Assert.That(Vector3.Distance(_other.transform.position, targetStart), Is.GreaterThan(0.5f), "当たった車両が動いていない（判定にならない）");
            Assert.That(Quaternion.Angle(_other.transform.rotation, targetRotation), Is.GreaterThan(5f), "当たった車両が回っていない（判定にならない）");
            Assert.That(Vector3.Distance(slot.position, point), Is.LessThan(1e-4f), "着弾が車両に付いて動いた");
            Assert.That(Quaternion.Angle(slot.rotation, rotation), Is.LessThan(1e-3f), "着弾が車両に付いて回った");
            Assert.That(Vector3.Distance(probe.Sounds[0].transform.position, point), Is.LessThan(1e-4f), "着弾音が車両に付いて動いた");
            Assert.That(probe.Sounds[0].isPlaying, Is.True, "着弾音が止まった");
            Assert.That(probe.Container.parent, Is.Null, "着弾の容器が車両の下に戻った");
            Assert.That(Vector3.Distance(probe.Container.position, containerPosition), Is.LessThan(1e-4f), "着弾の容器が動いた");
            AssertImpactCounts(probe, new[] { 1, 0 }, "車両が走った後");
            Debug.Log($"[S5] 受けた発射でほかの車両に着弾：撃った車両 {Vector3.Distance(_vehicleRoot.transform.position, shooterStart):F2} m・" +
                      $"当たった車両 {Vector3.Distance(_other.transform.position, targetStart):F2} m 動いた後も、スロットと着弾音のずれ {Vector3.Distance(slot.position, point):E1} m。申告 0。");
        }

        [UnityTest]
        public IEnumerator 武器の所有権を失って消えた自分の砲弾は着弾を出さない()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.shellSpeed = 2f));
            yield return PhysicsSeconds(1f);
            ImpactProbe probe = ImpactsOf();
            yield return BoardAndHoldFire(true);
            yield return null;
            yield return null;
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(1), "飛んでいる砲弾がない（判定にならない）");

            Session.SetOwner(Session.SpawnRemotePlayer("B"), WeaponObject);
            yield return null;
            Assert.That(ActiveShells(_vehicleRoot, true), Is.EqualTo(0), "所有権を失っても自分の砲弾が飛んでいる");

            // 止めなければ床に落ちて着弾を出すだけの時間（秒速 2 m・砲口の高さから 1.5 秒）待つ。
            yield return PollImpacts(probe, 1.5f);
            AssertImpactCounts(probe, new[] { 0, 0 }, "所有権を失って消えた砲弾");
            Assert.That(probe.Slots.Any(s => s.activeSelf), Is.False, "着弾のスロットが有効");
        }

        [UnityTest]
        public IEnumerator 車両を無効にすると着弾を止めて参照を保ち有効に戻しても鳴り直さず出し直しと破棄で外した容器を残さない()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, WeaponObject);
            yield return null;
            ImpactProbe probe = ImpactsOf();
            UdonBehaviour effects = EffectsUdon;
            Assert.That(ImpactContainers(), Is.EqualTo(1), "着弾の容器が 1 つではない");
            float now = Time.realtimeSinceStartup;
            InjectWeapon(WeaponUdon, now, 0f, 0f, true, 1, Vector3.zero, Vector3.forward);
            yield return ShootReceived(probe, now + 0.1f, 2, new Vector3(6f, 5f, 0f), Vector3.down);
            AssertImpactCounts(probe, new[] { 1, 0 }, "無効にする前の着弾");
            Assert.That(probe.Sounds[0].isPlaying, Is.True, "無効にする前に着弾音が鳴っていない（判定にならない）");
            Vector3 containerPosition = probe.Container.position;

            // 無効化：スロットと容器を止め、参照は保つ。元の親へは戻さない。
            _vehicleRoot.SetActive(false);
            yield return null;
            Assert.That(probe.Slots[0].activeSelf, Is.False, "無効にしても着弾のスロットが有効");
            Assert.That(probe.Container.gameObject.activeSelf, Is.False, "無効にしても着弾の容器が有効");
            Assert.That(probe.Sounds[0].isPlaying, Is.False, "無効にしても着弾音が鳴っている");
            Assert.That(probe.Container.parent, Is.Null, "着弾の容器を車両の下に戻した");
            Assert.That(Vector3.Distance(probe.Container.position, containerPosition), Is.LessThan(1e-4f), "着弾の容器が動いた");
            Assert.That(Read<Transform>(effects, nameof(Effects.impactContainer)), Is.SameAs(probe.Container), "着弾の容器の参照が変わった");
            Assert.That(Read<GameObject[]>(effects, nameof(Effects.impactSlots)), Is.EqualTo(probe.Slots), "着弾のスロットの参照が変わった");
            Assert.That(ImpactContainers(), Is.EqualTo(1), "無効にして着弾の容器が増えたか消えた");

            // 有効化：容器だけを戻す。使い終えたスロットは鳴り直さず、次の着弾は続きのスロットで出す。
            _vehicleRoot.SetActive(true);
            yield return null;
            yield return null;
            probe.Poll();
            Assert.That(probe.Container.gameObject.activeSelf, Is.True, "有効に戻しても着弾の容器が無効");
            Assert.That(probe.Container.parent, Is.Null, "着弾の容器が車両の下にある");
            Assert.That(probe.Slots.Any(s => s.activeSelf), Is.False, "有効に戻すと着弾のスロットも有効になった");
            AssertImpactCounts(probe, new[] { 1, 0 }, "有効に戻した後（鳴り直さない）");
            Assert.That(ImpactContainers(), Is.EqualTo(1), "有効に戻して着弾の容器が増えた");
            yield return ShootReceived(probe, now + 0.2f, 3, new Vector3(-6f, 5f, 0f), Vector3.down);
            AssertImpactCounts(probe, new[] { 1, 1 }, "有効に戻した後の着弾");

            // 出し直し：前の車両と一緒に、外した容器も消える。新しい車両の容器は 1 つだけ。
            Transform oldContainer = probe.Container;
            yield return HandOverBeforeDestroy(other);
            _vehicleRoot = YakimaTankPlayTuning.Respawn(_vehicleRoot, _prefab, Working(_ => { }));
            _vehicle = YakimaTankRuntimeValues.FindVehicle(_vehicleRoot);
            yield return null;
            yield return null;
            Assert.That(oldContainer == null, Is.True, "出し直した前の車両の着弾の容器が残っている");
            Assert.That(ImpactContainers(), Is.EqualTo(1), "出し直して着弾の容器が 1 つではない");
            Assert.That(Read<Transform>(EffectsUdon, nameof(Effects.impactContainer)).parent, Is.Null, "出し直した車両が着弾の容器を外していない");

            // 無効にした車両の破棄でも、外した容器が消える。
            yield return HandOverBeforeDestroy(other);
            _vehicleRoot.SetActive(false);
            yield return null;
            Object.Destroy(_vehicleRoot);
            yield return null;
            yield return null;
            Assert.That(ImpactContainers(), Is.EqualTo(0), "無効にした車両を破棄しても着弾の容器が残っている");
        }

        /// <summary>
        /// 車両を消す前に、車体の所有権をほかの人へ渡して送る要求を止め、たまった要求が処理されるまで待つ。
        /// ClientSim は送る要求を 50 ミリ秒ごとにまとめて処理し、その前に車両が消えると例外のログを出す（基底の後処理と同じ理由）。
        /// </summary>
        private IEnumerator HandOverBeforeDestroy(VRCPlayerApi other)
        {
            Session.SetOwner(other, _vehicleRoot);
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 0.2f)
            {
                yield return null;
            }
        }
    }
}
