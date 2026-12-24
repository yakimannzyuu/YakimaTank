using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Effects = Yakimannzyuu.YakimaTank.YakimaTankVehicleEffects;
using Life = Yakimannzyuu.YakimaTank.YakimaTankLife;
using Weapon = Yakimannzyuu.YakimaTank.YakimaTankWeaponSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// HP・破壊・復活の同期（仕様書 0.6.0 の 3 節の PlayMode）と、表示の初期化の入口・破壊の表示（#15 の FX-RST-01・FX-DST-01・FX-DST-02）。
    /// ClientSim は、オーナー宛てのイベントをいつも自分で実行し、送った人も自分になる。受ける申告は <see cref="YakimaTankLife._AcceptHit"/> に、
    /// 受ける状態は <see cref="YakimaTankLife._AcceptState"/> に直接入れる。自分の車両は一覧の 0 番、相手は 1 番。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private const int OwnIndex = 0;
        private const int ShooterIndex = 1;

        private UdonBehaviour LifeUdon => Part(typeof(Life));

        private int Health => Read<int>(LifeUdon, nameof(Life.health));

        private int RespawnGeneration => Read<int>(LifeUdon, nameof(Life.respawnGeneration));

        private static int LocalId => Networking.LocalPlayer.playerId;

        /// <summary>自分の車両の横に相手の車両を置き、シーンの車両の一覧（自分 0 番・相手 1 番）を作る。settings は <see cref="Place"/> と同じ。</summary>
        private IEnumerator PlaceWithShooter(YakimaTankSetupSettingsV0_8 settings = null)
        {
            yield return Place(withPlayer: true, settings);
            _other = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + new Vector3(30f, 0f, 0f), _vehicleRoot.transform.rotation);
            SpawnRegistry(_vehicleRoot, _other);
            yield return PhysicsSeconds(0.5f);
            Assert.That(Read<int>(SyncUdon, nameof(YakimaTankVehicleSync.vehicleIndex)), Is.EqualTo(OwnIndex), "一覧の番号が知らされていない");
            Assert.That(Health, Is.EqualTo(100), "最初の HP");
        }

        private UdonBehaviour ShooterWeapon => YakimaTankRuntimeValues.FindBehaviour(_other, typeof(Weapon));

        private static void InjectHit(UdonBehaviour life, int player, int shooter, int fireNumber, int generation)
        {
            life.SetProgramVariable(nameof(Life.incomingHitPlayer), player);
            life.SetProgramVariable(nameof(Life.incomingHitShooter), shooter);
            life.SetProgramVariable(nameof(Life.incomingHitNumber), fireNumber);
            life.SetProgramVariable(nameof(Life.incomingHitGeneration), generation);
            life.SendCustomEvent(nameof(Life._AcceptHit));
        }

        /// <summary>受ける生存の状態を入れる。applied は #7 の適用済みの番号（既定は初期基準の 0）、format は形式（既定は今の形式）。</summary>
        private static void InjectLife(UdonBehaviour life, float sendTime, int health, int generation, int[] players, int[] numbers, int applied = 0,
            byte format = Life.SyncFormat)
        {
            life.SetProgramVariable(nameof(Life.syncFormat), format);
            life.SetProgramVariable(nameof(Life.syncResetApplied), applied);
            life.SetProgramVariable(nameof(Life.syncHealth), health);
            life.SetProgramVariable(nameof(Life.syncRespawnGeneration), generation);
            life.SetProgramVariable(nameof(Life.syncHitPlayers), players);
            life.SetProgramVariable(nameof(Life.syncHitNumbers), numbers);
            life.SetProgramVariable(nameof(Life.incomingSendTime), sendTime);
            life.SendCustomEvent(nameof(Life._AcceptState));
        }

        private int LastHitResult => Read<int>(LifeUdon, nameof(Life.lastHitResult));

        /// <summary>4 発（既定のダメージ 25）当てて破壊する。番号は first から。</summary>
        private void DestroyByHits(int first)
        {
            for (int number = first; number < first + 4; number++)
            {
                InjectHit(LifeUdon, LocalId, ShooterIndex, number, RespawnGeneration);
            }

            Assert.That(Health, Is.EqualTo(0), "破壊されない（判定にならない）");
        }

        [UnityTest]
        public IEnumerator 同じ命中を2回入れてもHPは1回分だけ減り番号が進めば減りHPのバーが縮む()
        {
            yield return PlaceWithShooter();
            UdonBehaviour life = LifeUdon;
            int requested = Read<int>(life, nameof(Life.requestedCount));

            InjectHit(life, LocalId, ShooterIndex, 5, 0);
            Assert.That(Health, Is.EqualTo(75), "ダメージは撃った車両の武器の値（既定 25）");
            Assert.That(Read<int>(life, nameof(Life.requestedCount)), Is.EqualTo(requested + 1), "HP を変えたら送る");

            InjectHit(life, LocalId, ShooterIndex, 5, 0);
            Assert.That(Health, Is.EqualTo(75), "同じ命中を 2 回数えた");
            Assert.That(LastHitResult, Is.EqualTo(Life.HitDuplicate));
            InjectHit(life, LocalId, ShooterIndex, 4, 0);
            Assert.That(Health, Is.EqualTo(75), "前の番号の命中を数えた");

            InjectHit(life, LocalId, ShooterIndex, 6, 0);
            Assert.That(Health, Is.EqualTo(50));
            Assert.That(Read<int>(life, nameof(Life.acceptedHits)), Is.EqualTo(2));
            Assert.That(Read<int>(life, nameof(Life.rejectedHits)), Is.EqualTo(2));

            yield return null;
            var fill = (Transform)life.GetProgramVariable(nameof(Life.healthFill));
            Assert.That(fill.localScale.x, Is.EqualTo(0.5f).Within(1e-4f), "HP のバーの長さ");
        }

        [UnityTest]
        public IEnumerator 自分自身や範囲の外の車両からの申告と負の発射の番号は使わない()
        {
            yield return PlaceWithShooter();

            InjectHit(LifeUdon, LocalId, OwnIndex, 1, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitBadShooter), "自分自身");
            InjectHit(LifeUdon, LocalId, 2, 1, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitBadShooter), "一覧の範囲の外");
            InjectHit(LifeUdon, LocalId, ShooterIndex, -1, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitBadNumber));
            Assert.That(Health, Is.EqualTo(100));
        }

        [UnityTest]
        public IEnumerator 送った人が撃った車両の武器のオーナーでない申告は使わない()
        {
            yield return PlaceWithShooter();
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, ShooterWeapon.gameObject);
            yield return null;

            InjectHit(LifeUdon, LocalId, ShooterIndex, 1, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitWrongSender), "武器を持っていない自分の申告");
            Assert.That(Health, Is.EqualTo(100));

            InjectHit(LifeUdon, other.playerId, ShooterIndex, 1, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitUse), "武器のオーナーの申告");
            Assert.That(Health, Is.EqualTo(75));
        }

        [UnityTest]
        public IEnumerator オーナー以外は申告でHPを書かず受けた状態を確かめて使う()
        {
            yield return PlaceWithShooter();
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, _vehicleRoot);
            yield return null;
            UdonBehaviour life = LifeUdon;
            int requested = Read<int>(life, nameof(Life.requestedCount));

            InjectHit(life, LocalId, ShooterIndex, 1, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitNotOwner));
            Assert.That(Health, Is.EqualTo(100), "オーナー以外が HP を書いた");
            Assert.That(Read<int>(life, nameof(Life.requestedCount)), Is.EqualTo(requested), "オーナー以外が送った");

            float now = Time.realtimeSinceStartup;
            InjectLife(life, now, 40, 2, new[] { Life.NoPlayer, other.playerId }, new[] { -1, 3 });
            Assert.That(Health, Is.EqualTo(40));
            Assert.That(RespawnGeneration, Is.EqualTo(2));

            InjectLife(life, now - 0.1f, 90, 2, new[] { Life.NoPlayer, other.playerId }, new[] { -1, 3 });
            InjectLife(life, now + 0.1f, 101, 2, new[] { Life.NoPlayer, other.playerId }, new[] { -1, 3 });
            InjectLife(life, now + 0.2f, 90, 2, new[] { Life.NoPlayer }, new[] { -1 });
            Assert.That(Health, Is.EqualTo(40), "古い時刻・最大より大きい HP・シーンの車両の数と違う配列の状態を使った");
            Assert.That(Read<int>(life, nameof(Life.rejectedCount)), Is.EqualTo(3));
        }

        [UnityTest]
        public IEnumerator 破壊されると乗員が降り乗車の判定が無効になり走行の入力が止まる()
        {
            yield return PlaceWithShooter();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 100f));
            yield return PhysicsSeconds(0.5f);
            yield return Board();

            DestroyByHits(1);
            yield return null;

            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.False, "破壊されても座ったまま");
            Assert.That(BoardingArea.enabled, Is.False, "破壊の間に乗車の判定が有効");
            Part(typeof(YakimaTankBoarding)).SendCustomEvent("_interact");
            yield return null;
            yield return null;
            Assert.That(Flag(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.localSeated)), Is.False, "破壊の間に乗れた");

            SetInput(1f, 0f, 0f);
            yield return PhysicsSeconds(0.5f);
            Assert.That(Read<float>(_vehicle, nameof(YakimaTankVehicle.throttleInput)), Is.EqualTo(0f), "破壊の間に走行の入力が残る");
            Assert.That(Mathf.Abs(ForwardSpeed), Is.LessThan(0.1f), "破壊の間に走った");

            yield return null;
            var fill = (Transform)LifeUdon.GetProgramVariable(nameof(Life.healthFill));
            Assert.That(fill.localScale.x, Is.EqualTo(0f), "破壊の間の HP のバー");
        }

        [UnityTest]
        public IEnumerator 破壊の間は座っていても撃てず破壊が解けると撃てる()
        {
            yield return PlaceWithShooter();
            yield return BoardAndHoldFire(false);
            yield return null;
            Assert.That(FireNumber, Is.EqualTo(0), "座る前に撃っている（判定にならない）");

            // 座席への知らせを通さずに HP だけを 0 にし、武器が自分で生存の状態を見て撃たないことを確かめる（座席が降ろす前の間）。
            LifeUdon.SetProgramVariable(nameof(Life.health), 0);
            HoldFire(true);
            for (int frame = 0; frame < 5; frame++)
            {
                yield return null;
            }

            Assert.That(FireNumber, Is.EqualTo(0), "破壊の間に撃った");

            LifeUdon.SetProgramVariable(nameof(Life.health), 100);
            float start = Time.realtimeSinceStartup;
            while (FireNumber == 0 && Time.realtimeSinceStartup - start < 1f)
            {
                yield return null;
            }

            Assert.That(FireNumber, Is.EqualTo(1), "破壊が解けても撃てない");
        }

        [UnityTest]
        public IEnumerator Startの前に届いた生存の状態も使いStartで最大に戻さない()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");

            // 途中参加で、車両の Start より先に状態が届いた場合を作る。非アクティブの入れ物の中で複製して登録し、Start の前に入れる。
            var holder = new GameObject("BeforeStart");
            holder.SetActive(false);
            _other = Object.Instantiate(_prefab, new Vector3(30f, SpawnHeight, 0f), Quaternion.identity, holder.transform);
            foreach (UdonBehaviour behaviour in _other.GetComponentsInChildren<UdonBehaviour>(true))
            {
                UdonManager.Instance.RegisterUdonBehaviour(behaviour);
            }

            Session.SetOwner(other, _other);
            UdonBehaviour life = YakimaTankRuntimeValues.FindBehaviour(_other, typeof(Life));
            InjectLife(life, Time.realtimeSinceStartup, 40, 2, new int[0], new int[0]);
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(40), "Start の前に届いた状態を使わない");

            _other.transform.SetParent(null, true);
            Object.Destroy(holder);
            yield return null;
            yield return null;

            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(40), "Start で HP を最大に戻した");
            Assert.That(Read<int>(life, nameof(Life.respawnGeneration)), Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator 待ち時間の後に復活し車体と武器とHPが初期値に戻り世代が進む()
        {
            yield return PlaceWithShooter();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 0.5f));
            yield return PhysicsSeconds(0.5f);
            Vector3 spawn = _vehicleRoot.transform.position;
            Body.position = spawn + new Vector3(0f, 0f, 5f);
            _vehicleRoot.transform.position = Body.position;
            UdonBehaviour weapon = WeaponUdon;
            weapon.SetProgramVariable(nameof(Weapon.yaw), 40f);
            weapon.SetProgramVariable(nameof(Weapon.loaded), false);
            int vehicleGeneration = Read<int>(_vehicle, nameof(YakimaTankVehicle.generation));
            yield return PhysicsSeconds(0.2f);

            DestroyByHits(1);
            yield return PhysicsSeconds(0.2f);
            Assert.That(Health, Is.EqualTo(0), "待ち時間の前に復活した");

            float start = Time.realtimeSinceStartup;
            while (RespawnGeneration == 0 && Time.realtimeSinceStartup - start < 3f)
            {
                yield return null;
            }

            Assert.That(RespawnGeneration, Is.EqualTo(1), "復活しない");
            Assert.That(Health, Is.EqualTo(100));
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.generation)), Is.EqualTo(vehicleGeneration + 1), "車体の世代が進まない");
            Vector3 offset = _vehicleRoot.transform.position - spawn;
            Assert.That(new Vector2(offset.x, offset.z).magnitude, Is.LessThan(0.5f), "最初の位置に戻らない " + offset.ToString("F2"));
            Assert.That(Read<float>(weapon, nameof(Weapon.yaw)), Is.EqualTo(0f), "砲塔の角度が戻らない");
            Assert.That(Flag(weapon, nameof(Weapon.loaded)), Is.True, "装填済みに戻らない");
            Assert.That(BoardingArea.enabled, Is.True, "復活しても乗車の判定が無効のまま");
        }

        [UnityTest]
        public IEnumerator 復活の前の世代に対する申告は使わず復活の前に撃ち復活の後に当たった弾は使う()
        {
            yield return PlaceWithShooter();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 0f));
            yield return PhysicsSeconds(0.5f);
            DestroyByHits(1);
            float start = Time.realtimeSinceStartup;
            while (RespawnGeneration == 0 && Time.realtimeSinceStartup - start < 3f)
            {
                yield return null;
            }

            Assert.That(RespawnGeneration, Is.EqualTo(1), "復活しない（判定にならない）");

            InjectHit(LifeUdon, LocalId, ShooterIndex, 5, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitOldGeneration), "復活の前の世代に対する申告");
            Assert.That(Health, Is.EqualTo(100));

            // 5 番は復活の前に撃った弾。当たったと判定した時点の世代は今の世代。
            InjectHit(LifeUdon, LocalId, ShooterIndex, 5, 1);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitUse));
            Assert.That(Health, Is.EqualTo(75));
        }

        [UnityTest]
        public IEnumerator オーナーが代わっても受けたHPと処理した命中を引き継ぐ()
        {
            yield return PlaceWithShooter();
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, _vehicleRoot);
            yield return null;
            InjectLife(LifeUdon, Time.realtimeSinceStartup, 50, 0, new[] { Life.NoPlayer, LocalId }, new[] { -1, 2 });
            Assert.That(Health, Is.EqualTo(50), "受けた状態を使わない（判定にならない）");

            Session.SetOwner(Networking.LocalPlayer, _vehicleRoot);
            yield return null;
            Assert.That(Flag(LifeUdon, nameof(Life.isOwnerMode)), Is.True);

            InjectHit(LifeUdon, LocalId, ShooterIndex, 2, 0);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitDuplicate), "前のオーナーが処理した命中を数えた");
            InjectHit(LifeUdon, LocalId, ShooterIndex, 3, 0);
            Assert.That(Health, Is.EqualTo(25), "受けた HP から引いていない");
        }

        [UnityTest]
        public IEnumerator 破壊のまま所有権を受け取ると新しいオーナーが待ち時間を数え直して復活させる()
        {
            yield return PlaceWithShooter();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 0.5f));
            yield return PhysicsSeconds(0.2f);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            Session.SetOwner(other, _vehicleRoot);
            yield return null;
            InjectLife(LifeUdon, Time.realtimeSinceStartup, 0, 3, new[] { Life.NoPlayer, other.playerId }, new[] { -1, 9 });
            yield return PhysicsSeconds(1f);
            Assert.That(RespawnGeneration, Is.EqualTo(3), "オーナー以外が復活させた");

            Session.SetOwner(Networking.LocalPlayer, _vehicleRoot);
            yield return null;
            Assert.That(Read<float>(LifeUdon, nameof(Life.respawnTimer)), Is.LessThan(0.2f), "待ち時間を数え直していない");
            float start = Time.realtimeSinceStartup;
            while (RespawnGeneration == 3 && Time.realtimeSinceStartup - start < 3f)
            {
                yield return null;
            }

            Assert.That(RespawnGeneration, Is.EqualTo(4), "新しいオーナーが復活させない");
            Assert.That(Health, Is.EqualTo(100));
        }

        [UnityTest]
        public IEnumerator 自分の砲弾がほかの車両に当たると申告が届いて相手のHPが減る()
        {
            yield return Place(withPlayer: true);
            PlaceTarget(20f);
            yield return PhysicsSeconds(1f);
            UdonBehaviour targetLife = YakimaTankRuntimeValues.FindBehaviour(_other, typeof(Life));
            Assert.That(Read<int>(targetLife, nameof(Life.health)), Is.EqualTo(100));

            yield return BoardAndHoldFire(true);
            float start = Time.realtimeSinceStartup;
            while (Read<int>(targetLife, nameof(Life.health)) == 100 && Time.realtimeSinceStartup - start < 2f)
            {
                yield return null;
            }

            HoldFire(false);
            Assert.That(Read<int>(WeaponUdon, nameof(Weapon.sentHits)), Is.EqualTo(1), "申告を送っていない");
            Assert.That(Read<int>(targetLife, nameof(Life.health)), Is.EqualTo(75), "申告が届いて HP が減っていない");
            Assert.That(Read<int>(targetLife, nameof(Life.acceptedHits)), Is.EqualTo(1));
            Assert.That(Health, Is.EqualTo(100), "撃った自分の HP が減った");
        }

        // ---- 表示の初期化の入口（#15 SPEC 1.2、FX-RST-01） ----

        /// <summary>
        /// 演出の Udon を外した 2 台目を、Start の前の状態（非アクティブの入れ物の中）で作り、車体と武器を owner のものにする。<see cref="StartClone"/> で有効にする。
        /// 外すのは登録の前。登録してから消すと、有効になったことのない物は OnDestroy が呼ばれず（Unity の仕様）、消えた Udon が登録に残りうるため。
        /// </summary>
        private UdonBehaviour CloneLifeWithoutEffects(VRCPlayerApi owner)
        {
            var holder = new GameObject("BeforeStart");
            holder.SetActive(false);
            _other = Object.Instantiate(_prefab, new Vector3(30f, SpawnHeight, 0f), Quaternion.identity, holder.transform);
            UdonBehaviour effects = YakimaTankRuntimeValues.FindBehaviour(_other, typeof(YakimaTankVehicleEffects));
            Assert.That(effects, Is.Not.Null, "外す前の演出の Udon がない（判定にならない）");
            Object.DestroyImmediate(effects.gameObject);
            Assert.That(YakimaTankRuntimeValues.FindBehaviour(_other, typeof(YakimaTankVehicleEffects)), Is.Null, "演出の Udon が残っている");
            foreach (UdonBehaviour behaviour in _other.GetComponentsInChildren<UdonBehaviour>(true))
            {
                UdonManager.Instance.RegisterUdonBehaviour(behaviour);
            }

            Session.SetOwner(owner, _other);
            Session.SetOwner(owner, YakimaTankRuntimeValues.FindBehaviour(_other, typeof(Weapon)).gameObject);
            return YakimaTankRuntimeValues.FindBehaviour(_other, typeof(Life));
        }

        /// <summary>表示の入口が書いてはいけない値（HP・世代・武器・送る要求と申告の数）を 1 つの文字列にまとめる。</summary>
        private static string GameState(GameObject root)
        {
            UdonBehaviour life = YakimaTankRuntimeValues.FindBehaviour(root, typeof(Life));
            UdonBehaviour weapon = YakimaTankRuntimeValues.FindBehaviour(root, typeof(Weapon));
            UdonBehaviour sync = YakimaTankRuntimeValues.FindBehaviour(root, typeof(YakimaTankVehicleSync));
            return string.Join(", ",
                Value(life, nameof(Life.health)), Value(life, nameof(Life.respawnGeneration)), Value(life, nameof(Life.requestedCount)),
                Value(weapon, nameof(Weapon.yaw)), Value(weapon, nameof(Weapon.pitch)), Value(weapon, nameof(Weapon.loaded)),
                Value(weapon, nameof(Weapon.fireNumber)), Value(weapon, nameof(Weapon.requestedCount)), Value(weapon, nameof(Weapon.sentHits)),
                Value(sync, nameof(YakimaTankVehicleSync.requestedCount)));

            string Value(UdonBehaviour behaviour, string name) => name + "=" + behaviour.GetProgramVariable(name);
        }

        private static void AssertPresentation(UdonBehaviour life, int requests, int generation, string message)
        {
            Assert.That(Read<int>(life, nameof(Life.presentationRequests)), Is.EqualTo(requests), message + "（初期化を求めた数）");
            Assert.That(Read<int>(life, nameof(Life.presentationGeneration)), Is.EqualTo(generation), message + "（初期化を求めた世代）");
        }

        private static void CallResetPresentation(UdonBehaviour life, GameObject root)
        {
            string before = GameState(root);
            life.SendCustomEvent(nameof(Life._ResetPresentation));
            Assert.That(GameState(root), Is.EqualTo(before), "表示の入口が HP・世代・武器・送る要求を変えた");
        }

        [UnityTest]
        public IEnumerator 演出のない車両のオーナーはStartで表示の初期化を1件求め同じ世代の呼出しでは求めず健在の次の世代で1件だけ求める()
        {
            yield return Place(withPlayer: true);
            UdonBehaviour life = CloneLifeWithoutEffects(Networking.LocalPlayer);
            yield return StartClone();
            Assert.That(Flag(life, nameof(Life.isOwnerMode)), Is.True, "オーナーで始まっていない（判定にならない）");
            AssertPresentation(life, 1, 0, "Start の後の最初の世代");

            CallResetPresentation(life, _other);
            CallResetPresentation(life, _other);
            AssertPresentation(life, 1, 0, "同じ世代を 2 回");

            // #7 の健在から健在への確定リセットを模す。#7 は HP と世代を確定した後に入口を呼ぶ。
            life.SetProgramVariable(nameof(Life.respawnGeneration), 1);
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(100), "健在でない（判定にならない）");
            CallResetPresentation(life, _other);
            CallResetPresentation(life, _other);
            AssertPresentation(life, 2, 1, "健在の次の世代を 2 回");
            Assert.That(Flag(life, nameof(Life.presentationPending)), Is.True, "表示先がないのに、初期化を渡し済みにした");
        }

        [UnityTest]
        public IEnumerator 演出のない車両でStartの前に届いた状態はStartで最新の世代の1件だけ初期化を求め同じ世代の受信では求めず健在の次の世代で1件求める()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            UdonBehaviour life = CloneLifeWithoutEffects(other);
            float now = Time.realtimeSinceStartup;
            InjectLife(life, now, 40, 2, new int[0], new int[0]);
            InjectLife(life, now + 0.1f, 60, 3, new int[0], new int[0]);
            Assert.That(Read<int>(life, nameof(Life.respawnGeneration)), Is.EqualTo(3), "Start の前に届いた状態を使わない（判定にならない）");
            AssertPresentation(life, 0, 0, "Start の前（準備前）");
            Assert.That(Flag(life, nameof(Life.presentationPending)), Is.False, "Start の前に初期化を求めた");

            yield return StartClone();
            AssertPresentation(life, 1, 3, "Start の後は最新の世代だけ");

            InjectLife(life, now + 0.2f, 60, 3, new int[0], new int[0]);
            InjectLife(life, now + 0.3f, 35, 3, new int[0], new int[0]);
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(35), "同じ世代の状態を使わない（判定にならない）");
            AssertPresentation(life, 1, 3, "同じ世代を 2 回受けた");

            InjectLife(life, now + 0.4f, 100, 4, new int[0], new int[0]);
            CallResetPresentation(life, _other);
            InjectLife(life, now + 0.5f, 100, 4, new int[0], new int[0]);
            CallResetPresentation(life, _other);
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(100), "健在の次の世代を使わない（判定にならない）");
            AssertPresentation(life, 2, 4, "健在の次の世代を 2 回受け、そのたびに入口も呼んだ");
            Assert.That(Flag(life, nameof(Life.presentationPending)), Is.True, "表示先がないのに、初期化を渡し済みにした");
        }

        [UnityTest]
        public IEnumerator オーナーは被弾と破壊では表示の初期化を求めず待ち時間の後の復活で新しい世代の1件だけ求める()
        {
            yield return PlaceWithShooter();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 0.5f));
            yield return PhysicsSeconds(0.2f);
            UdonBehaviour life = LifeUdon;
            AssertPresentation(life, 1, 0, "Start の後の最初の世代");

            DestroyByHits(1);
            AssertPresentation(life, 1, 0, "同じ世代の被弾と破壊");

            float start = Time.realtimeSinceStartup;
            while (RespawnGeneration == 0 && Time.realtimeSinceStartup - start < 3f)
            {
                yield return null;
            }

            Assert.That(RespawnGeneration, Is.EqualTo(1), "復活しない（判定にならない）");
            AssertPresentation(life, 2, 1, "復活した新しい世代");
        }

        [UnityTest]
        public IEnumerator 受ける前にStartした非オーナーは仮の最大HPで表示の初期化を求めず最初の有効な状態で求める()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            UdonBehaviour life = CloneLifeWithoutEffects(other);
            yield return StartClone();
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(100), "Start の仮の最大 HP でない（判定にならない）");
            AssertPresentation(life, 0, 0, "受ける前の Start");

            CallResetPresentation(life, _other);
            AssertPresentation(life, 0, 0, "受ける前に入口を呼んだ");

            float now = Time.realtimeSinceStartup;
            InjectLife(life, now, 101, 0, new int[0], new int[0]);
            Assert.That(Read<int>(life, nameof(Life.rejectedCount)), Is.EqualTo(1), "最大より大きい HP の状態を使った（判定にならない）");
            AssertPresentation(life, 0, 0, "確かめで外れた状態");

            InjectLife(life, now + 0.1f, 100, 0, new int[0], new int[0]);
            AssertPresentation(life, 1, 0, "最初の有効な状態（世代は仮の値と同じ 0）");
        }

        // ---- 破壊の表示と、復活・リセットで戻すもの（#15 の S6、FX-DST-01・FX-DST-02・FX-RST-01） ----

        /// <summary>撃破の音の素材の長さ（秒）。復活の待ち時間（<see cref="DestroyedRespawnSeconds"/>）より長くし、鳴っている途中の復活で止めず頭出しもしないのを見分ける。</summary>
        private const float BurstClipSeconds = 3f;

        /// <summary>撃破から復活までの待ち時間（秒）。撃破の音が鳴っている間に復活させる。</summary>
        private const float DestroyedRespawnSeconds = 1f;

        /// <summary>車両の破壊中の持続表示（煙）と撃破の瞬間。有効になった回数と、それぞれの音源。</summary>
        private sealed class DestroyedProbe
        {
            public GameObject Smoke;
            public GameObject Burst;
            public ActivationRecorder SmokeOn;
            public ActivationRecorder BurstOn;
            public AudioSource SmokeSound;
            public AudioSource BurstSound;
            public SoundStarts BurstStarts;
        }

        /// <summary>
        /// root の車両の、生成が演出の Udon に渡した破壊中の表示と撃破の瞬間。どちらも初期は無効で、煙はループする音源、撃破はループしない音源を持つこと。
        /// Start の前の複製（非アクティブの入れ物の中）にも付けられる。有効になった回数は OnEnable で数える。
        /// </summary>
        private static DestroyedProbe DestroyedOf(GameObject root)
        {
            UdonBehaviour effects = YakimaTankRuntimeValues.FindBehaviour(root, typeof(Effects));
            var smoke = Read<GameObject>(effects, nameof(Effects.destroyedEffect));
            var burst = Read<GameObject>(effects, nameof(Effects.destroyedBurst));
            Assert.That(smoke != null && burst != null, Is.True, "生成が破壊の表示を渡していない（判定にならない）");
            Assert.That(smoke.activeSelf || burst.activeSelf, Is.False, "破壊の表示が最初から有効");
            AudioSource smokeSound = smoke.GetComponentInChildren<AudioSource>(true);
            AudioSource burstSound = burst.GetComponentInChildren<AudioSource>(true);
            Assert.That(smokeSound != null && smokeSound.loop && burstSound != null && !burstSound.loop, Is.True, "破壊の表示の素材の音源が想定と違う（判定にならない）");
            return new DestroyedProbe
            {
                Smoke = smoke,
                Burst = burst,
                SmokeOn = smoke.AddComponent<ActivationRecorder>(),
                BurstOn = burst.AddComponent<ActivationRecorder>(),
                SmokeSound = smokeSound,
                BurstSound = burstSound,
                BurstStarts = new SoundStarts(burstSound),
            };
        }

        /// <summary>煙が有効か。煙を有効にした回数・撃破を出した回数・走行表示を初期化した回数（どれも累計）。音はフレームを待ってから <see cref="AssertDestroyedSounds"/> で見る。</summary>
        private static void AssertDestroyedShown(DestroyedProbe probe, UdonBehaviour effects, bool smoke, int smokeStarts, int bursts, int resets, string step)
        {
            Assert.That(probe.Smoke.activeSelf, Is.EqualTo(smoke), step + "：煙が有効か");
            Assert.That(probe.SmokeOn.Count, Is.EqualTo(smokeStarts), step + "：煙を有効にした回数（累計）");
            Assert.That(probe.BurstOn.Count, Is.EqualTo(bursts), step + "：撃破を出した回数（累計）");
            Assert.That(Read<int>(effects, nameof(Effects.driveResets)), Is.EqualTo(resets), step + "：走行表示を初期化した回数（累計）");
        }

        /// <summary>煙の音が鳴っているか（煙が有効な間だけ鳴る）と、撃破の音を頭から鳴らした回数（累計）。</summary>
        private static void AssertDestroyedSounds(DestroyedProbe probe, bool smoke, int bursts, string step)
        {
            probe.BurstStarts.Poll();
            Assert.That(probe.SmokeSound.isPlaying, Is.EqualTo(smoke), step + "：煙の音が鳴っているか");
            Assert.That(probe.BurstStarts.Count, Is.EqualTo(bursts), step + "：撃破の音を頭から鳴らした回数（累計）");
        }

        /// <summary>seconds 秒（実時間）、フレームごとに poll を呼ぶ。</summary>
        private static IEnumerator PollFor(float seconds, System.Action poll)
        {
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < seconds)
            {
                yield return null;
                poll();
            }
        }

        /// <summary>#7 の確定リセットを模す。#7 は、HP と復活の世代を確定した後に、同じクライアントで表示の初期化の入口を呼ぶ（SPEC 1.2）。健在（最大 HP）の次の世代にする。</summary>
        private static void ConfirmReset(UdonBehaviour life, GameObject root)
        {
            life.SetProgramVariable(nameof(Life.health), Life.MaxHealthPoints(Read<float>(life, nameof(Life.maxHealth))));
            life.SetProgramVariable(nameof(Life.respawnGeneration), Read<int>(life, nameof(Life.respawnGeneration)) + 1);
            CallResetPresentation(life, root);
        }

        [UnityTest]
        public IEnumerator オーナーが健在から破壊すると撃破を1回と煙を出し破壊の間は出し直さず復活では煙と走行表示だけを戻し撃破の音は最後まで鳴らして次の撃破で使い直す()
        {
            yield return PlaceWithShooter(FireSettings());
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = DestroyedRespawnSeconds));
            yield return WaitReady(_vehicle);
            UdonBehaviour effects = EffectsUdon;
            DestroyedProbe probe = DestroyedOf(_vehicleRoot);
            AudioSource engine = EngineSource();
            yield return Board();
            yield return null;
            Assert.That(engine.isPlaying, Is.True, "エンジン音が鳴っていない（判定にならない）");
            int resets = Read<int>(effects, nameof(Effects.driveResets));
            AssertDestroyedShown(probe, effects, false, 0, 0, resets, "健在");
            Assert.That(Flag(LifeUdon, nameof(Life.presentationPending)), Is.False, "Start で求めた初期化を演出の Udon へ渡したのに保留が残る");

            DestroyByHits(1);
            float burstStart = Time.realtimeSinceStartup;
            AssertDestroyedShown(probe, effects, true, 1, 1, resets, "同じ世代で健在 → HP 0（オーナーの初撃破）");
            Assert.That(engine.isPlaying, Is.False, "破壊でエンジン音を止めない");

            // 破壊の間：毎フレームの監視と、破壊の間の申告（使わない）の後の読み直しでも、煙も撃破も出し直さない。
            yield return PollFor(0.1f, probe.BurstStarts.Poll);
            InjectHit(LifeUdon, LocalId, ShooterIndex, 9, RespawnGeneration);
            Assert.That(LastHitResult, Is.EqualTo(Life.HitDestroyed), "破壊の間の申告を使った（判定にならない）");
            yield return PollFor(0.1f, probe.BurstStarts.Poll);
            Assert.That(RespawnGeneration, Is.EqualTo(0), "撃破の音を見る前に復活した（判定にならない）");
            AssertDestroyedShown(probe, effects, true, 1, 1, resets, "同じ世代で HP 0 → HP 0");
            AssertDestroyedSounds(probe, true, 1, "破壊の間");

            // 通常の復活：撃破の音が鳴っている間に、待ち時間の後のオーナーの復活が来る。
            float deadline = Time.realtimeSinceStartup + 3f;
            while (RespawnGeneration == 0 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                probe.BurstStarts.Poll();
            }

            Assert.That(RespawnGeneration, Is.EqualTo(1), "復活しない（判定にならない）");
            AssertDestroyedShown(probe, effects, false, 1, 1, resets + 1, "通常の復活（新しい世代で健在）");
            Assert.That(probe.Burst.activeSelf, Is.True, "復活で撃破を止めた");
            Assert.That(probe.BurstSound.isPlaying, Is.True, "復活で撃破の音を止めた");
            yield return null;
            AssertDestroyedSounds(probe, false, 1, "復活の後");

            // 撃破の音は、頭出しも中断もせず、素材の長さまで鳴って自然に終わる。撃破は次の撃破まで有効のまま。
            deadline = burstStart + BurstClipSeconds + 2f;
            while (probe.BurstSound.isPlaying && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                probe.BurstStarts.Poll();
            }

            float played = Time.realtimeSinceStartup - burstStart;
            Assert.That(probe.BurstSound.isPlaying, Is.False, "撃破の音が鳴り終わらない");
            Assert.That(played, Is.GreaterThanOrEqualTo(BurstClipSeconds - 0.2f), "撃破の音が素材の長さより前に止まった");
            AssertDestroyedShown(probe, effects, false, 1, 1, resets + 1, "撃破の音が鳴り終わった後");
            AssertDestroyedSounds(probe, false, 1, "撃破の音が鳴り終わった後");
            Assert.That(probe.Burst.activeSelf, Is.True, "鳴り終わった撃破を無効にした（次の撃破まで有効のまま）");

            // 次の撃破で使い直す。新しい世代でも、健在を見た後の破壊なので 1 回。
            DestroyByHits(5);
            AssertDestroyedShown(probe, effects, true, 2, 2, resets + 1, "復活の後の同じ世代で健在 → HP 0");
            yield return null;
            AssertDestroyedSounds(probe, true, 2, "2 回目の撃破");
            Debug.Log($"[S6] オーナー：健在 → HP 0 → HP 0（申告は使わない）→ 復活 → HP 0。煙の有効化 {probe.SmokeOn.Count} 回・撃破 {probe.BurstOn.Count} 回・" +
                      $"撃破の音の頭出し {probe.BurstStarts.Count} 回・走行表示の初期化 {Read<int>(effects, nameof(Effects.driveResets)) - resets} 回。1 回目の撃破の音は {played:F2} 秒鳴った。");
        }

        [UnityTest]
        public IEnumerator 確定リセットは煙と走行表示だけを戻して撃破と着弾の音を止めず健在から健在のリセットでは撃破を出さずリセットの後の走行と発射と着弾は同じ世代の遅い通知で戻らない()
        {
            yield return PlaceWithShooter(FireSettings());
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w =>
            {
                w.respawnDelay = 100f;
                w.animateRoadWheels = true;
            }));
            yield return WaitReady(_vehicle);
            Session.SetOwner(Session.SpawnRemotePlayer("B"), WeaponObject);
            yield return null;
            UdonBehaviour effects = EffectsUdon;
            UdonBehaviour life = LifeUdon;
            UdonBehaviour weapon = WeaponUdon;
            DestroyedProbe destroyed = DestroyedOf(_vehicleRoot);
            ImpactProbe impacts = ImpactsOf();
            (_, ActivationRecorder flash, AudioSource fireSound) = FireEffectsOf();
            var fireStarts = new SoundStarts(fireSound);
            System.Action poll = () =>
            {
                destroyed.BurstStarts.Poll();
                impacts.Poll();
                fireStarts.Poll();
            };

            // 初期の向きは、再適用で戻した後の向き。走らせて、輪と位相を初期から離しておく。
            Transform[] wheels = ShownWheels();
            Quaternion[] initial = wheels.Select(wheel => wheel.localRotation).ToArray();
            int resets = Read<int>(effects, nameof(Effects.driveResets));
            // 武器だけがほかの人の物なので、走行の入力は保留になる。車体の速度を直接入れる。
            System.Action roll = () =>
            {
                poll();
                Body.velocity = _vehicleRoot.transform.forward * 2f;
            };
            yield return PollFor(1f, roll);
            Assert.That(LeftPhase, Is.Not.EqualTo(0f), "位相が進んでいない（判定にならない）");
            Assert.That(LargestTurn(wheels, initial), Is.GreaterThan(1f), "輪が回っていない（判定にならない）");

            // リセットの前に、受けた発射を床に当てる。
            float now = Time.realtimeSinceStartup;
            InjectWeapon(weapon, now, 0f, 0f, true, 1, Vector3.zero, Vector3.forward);
            yield return ShootReceived(impacts, now + 0.1f, 2, new Vector3(6f, 5f, 0f), Vector3.down);
            AssertImpactCounts(impacts, new[] { 1, 0 }, "リセットの前の着弾");
            Transform slot = impacts.Slots[0].transform;
            Vector3 impactPoint = slot.position;
            Quaternion impactRotation = slot.rotation;

            DestroyByHits(1);
            AssertDestroyedShown(destroyed, effects, true, 1, 1, resets, "健在 → HP 0");
            yield return PollFor(0.3f, poll);
            Assert.That(destroyed.BurstSound.time, Is.GreaterThan(0.1f), "撃破の音の再生が進んでいない（頭から鳴らし直したかを判定できない）");
            AssertDestroyedSounds(destroyed, true, 1, "破壊の間");

            // #7 の確定リセット（破壊 → 健在の次の世代）。煙と走行表示だけを、その場で戻す。
            ConfirmReset(life, _vehicleRoot);
            AssertDestroyedShown(destroyed, effects, false, 1, 1, resets + 1, "#7 の確定リセット（破壊から）");
            Assert.That(Flag(life, nameof(Life.presentationPending)), Is.False, "確定リセットの初期化を演出の Udon へ渡したのに保留が残る");
            Assert.That(LeftPhase, Is.EqualTo(0f), "リセットで左の位相を 0 に戻さない");
            Assert.That(RightPhase, Is.EqualTo(0f), "リセットで右の位相を 0 に戻さない");
            Assert.That(LargestTurn(wheels, initial), Is.LessThan(0.01f), "リセットで輪を初期の向きに戻さない");
            Assert.That(destroyed.Burst.activeSelf, Is.True, "リセットで撃破を止めた");
            yield return null;
            poll();
            AssertDestroyedSounds(destroyed, false, 1, "#7 の確定リセットの後");
            Assert.That(destroyed.BurstSound.isPlaying, Is.True, "リセットで撃破の音を止めた");
            AssertImpactCounts(impacts, new[] { 1, 0 }, "リセットをまたいだ着弾");
            Assert.That(Vector3.Distance(slot.position, impactPoint), Is.LessThan(1e-4f), "リセットで着弾が動いた");
            Assert.That(Quaternion.Angle(slot.rotation, impactRotation), Is.LessThan(1e-3f), "リセットで着弾が回った");
            Assert.That(impacts.Sounds[0].isPlaying, Is.True, "リセットで着弾の音を止めた");

            // 健在から健在へのリセット。#7 の呼出しと Life の通知が重なり、入口を 2 回呼んでも 1 回。
            ConfirmReset(life, _vehicleRoot);
            CallResetPresentation(life, _vehicleRoot);
            AssertDestroyedShown(destroyed, effects, false, 1, 1, resets + 2, "健在 → 健在のリセット（入口を 2 回）");

            // リセットの後に走り、受けた発射を床に当てる。
            yield return PollFor(1f, roll);
            Assert.That(LeftPhase, Is.Not.EqualTo(0f), "リセットの後に位相が進まない（判定にならない）");
            yield return ShootReceived(impacts, now + 0.2f, 3, new Vector3(-6f, 5f, 0f), Vector3.down);
            poll();
            AssertFireShown(flash, fireStarts, 2, "リセットの後の発射");
            AssertImpactCounts(impacts, new[] { 1, 1 }, "リセットの後の着弾");

            // 同じ世代の遅い通知（#7 の重ねた呼出しと、演出の Udon への読み直し）。走行・発射・着弾を戻さない。
            float left = LeftPhase;
            float right = RightPhase;
            Quaternion[] turned = wheels.Select(wheel => wheel.localRotation).ToArray();
            Assert.That(LargestTurn(wheels, initial), Is.GreaterThan(1f), "リセットの後に輪が回っていない（判定にならない）");
            CallResetPresentation(life, _vehicleRoot);
            effects.SendCustomEvent(nameof(Effects._ApplyLife));
            poll();
            Assert.That(LeftPhase, Is.EqualTo(left), "同じ世代の遅い通知で左の位相を戻した");
            Assert.That(RightPhase, Is.EqualTo(right), "同じ世代の遅い通知で右の位相を戻した");
            Assert.That(LargestTurn(wheels, turned), Is.LessThan(1e-3f), "同じ世代の遅い通知で輪を戻した");
            AssertDestroyedShown(destroyed, effects, false, 1, 1, resets + 2, "同じ世代の遅い通知");
            AssertFireShown(flash, fireStarts, 2, "同じ世代の遅い通知");
            Assert.That(fireSound.isPlaying, Is.True, "同じ世代の遅い通知で発射音を止めた");
            AssertImpactCounts(impacts, new[] { 1, 1 }, "同じ世代の遅い通知");
            Assert.That(impacts.Sounds[1].isPlaying, Is.True, "同じ世代の遅い通知で着弾の音を止めた");
            Debug.Log($"[S6] #7 相当：健在 → HP 0 → 確定リセット → 健在 → 健在のリセット（入口 2 回）→ 発射と着弾 → 同じ世代の遅い通知。煙の有効化 {destroyed.SmokeOn.Count} 回・" +
                      $"撃破 {destroyed.BurstOn.Count} 回・撃破の音の頭出し {destroyed.BurstStarts.Count} 回・走行表示の初期化 {Read<int>(effects, nameof(Effects.driveResets)) - resets} 回・" +
                      $"閃光 {flash.Count} 回・着弾 {string.Join("/", impacts.Recorders.Select(r => r.Count))}。");
        }

        [UnityTest]
        public IEnumerator 途中参加で破壊済みの車両は撃破を出さずに煙だけを出し同じ世代と所有権の交代と外れた受信では出し直さず健在を見た後の破壊でだけ撃破を出す()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour life = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Life));
            UdonBehaviour effects = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Effects));
            DestroyedProbe probe = DestroyedOf(clone);
            float now = Time.realtimeSinceStartup;

            // Start の前に、世代 3 の破壊済み（HP 0）の状態が届く。
            InjectLife(life, now, 0, 3, new int[0], new int[0]);
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(0), "Start の前に届いた状態を使わない（判定にならない）");
            AssertDestroyedShown(probe, effects, false, 0, 0, 0, "Start の前に HP 0（世代 3）");

            yield return StartClone();
            AssertDestroyedShown(probe, effects, true, 1, 0, 1, "Start の後（初回が世代 3 で HP 0）");
            Assert.That(Flag(life, nameof(Life.presentationPending)), Is.False, "Start で求めた初期化を演出の Udon へ渡したのに保留が残る");
            AssertDestroyedSounds(probe, true, 0, "Start の後");

            InjectLife(life, now + 0.1f, 0, 3, new int[0], new int[0]);
            yield return null;
            AssertDestroyedShown(probe, effects, true, 1, 0, 1, "同じ世代で HP 0 → HP 0");

            // 所有権だけが別の人へ移り、新しいオーナーが同じ状態を送り直す。
            Session.SetOwner(Session.SpawnRemotePlayer("C"), clone);
            yield return null;
            InjectLife(life, now + 0.2f, 0, 3, new int[0], new int[0]);
            AssertDestroyedShown(probe, effects, true, 1, 0, 1, "所有権の交代");

            // 古い時刻と、確かめで外れる状態（最大より大きい HP）は使わない。
            InjectLife(life, now + 0.15f, 100, 4, new int[0], new int[0]);
            InjectLife(life, now + 0.3f, 101, 4, new int[0], new int[0]);
            Assert.That(Read<int>(life, nameof(Life.rejectedCount)), Is.EqualTo(2), "古い時刻か外れた状態を使った（判定にならない）");
            AssertDestroyedShown(probe, effects, true, 1, 0, 1, "古い時刻・外れた状態");

            InjectLife(life, now + 0.4f, 100, 4, new int[0], new int[0]);
            AssertDestroyedShown(probe, effects, false, 1, 0, 2, "新しい世代で健在");
            yield return null;
            AssertDestroyedSounds(probe, false, 0, "新しい世代で健在");

            InjectLife(life, now + 0.5f, 40, 4, new int[0], new int[0]);
            AssertDestroyedShown(probe, effects, false, 1, 0, 2, "同じ世代で被弾");
            InjectLife(life, now + 0.6f, 0, 4, new int[0], new int[0]);
            AssertDestroyedShown(probe, effects, true, 2, 1, 2, "同じ世代で健在 → HP 0");
            yield return PollFor(0.3f, probe.BurstStarts.Poll);
            AssertDestroyedSounds(probe, true, 1, "同じ世代で健在 → HP 0");
            Assert.That(probe.BurstSound.time, Is.GreaterThan(0.1f), "撃破の音の再生が進んでいない（次の撃破で頭から鳴らし直したかを判定できない）");

            // 中間（世代 5 の健在）を見ずに、世代 6 を HP 0 で受ける。未観測の復活と再撃破を推定しない。
            InjectLife(life, now + 0.7f, 0, 6, new int[0], new int[0]);
            AssertDestroyedShown(probe, effects, true, 2, 1, 3, "健在を見ずに次の世代を HP 0 で受ける");

            InjectLife(life, now + 0.8f, 100, 7, new int[0], new int[0]);
            InjectLife(life, now + 0.9f, 100, 8, new int[0], new int[0]);
            AssertDestroyedShown(probe, effects, false, 2, 1, 5, "新しい世代で健在 → 健在から健在へのリセット");

            InjectLife(life, now + 1f, 0, 8, new int[0], new int[0]);
            AssertDestroyedShown(probe, effects, true, 3, 2, 5, "リセットの後の同じ世代で健在 → HP 0");

            // 破壊のまま自分がオーナーになる。受けた基準のまま、同じ世代では初期化も撃破も出し直さない。
            int requests = Read<int>(life, nameof(Life.presentationRequests));
            Session.SetOwner(Networking.LocalPlayer, clone);
            yield return null;
            Assert.That(Flag(life, nameof(Life.isOwnerMode)), Is.True, "オーナーになっていない（判定にならない）");
            AssertDestroyedShown(probe, effects, true, 3, 2, 5, "破壊のまま自分がオーナーになる");
            Assert.That(Read<int>(life, nameof(Life.presentationRequests)), Is.EqualTo(requests), "オーナーになって表示の初期化を求め直した");
            AssertDestroyedSounds(probe, true, 2, "破壊のまま自分がオーナーになる");
            Debug.Log($"[S6] 途中参加：Start の前に世代 3 で HP 0 → Start → 同じ世代 → 所有権の交代 → 外れた受信 → 世代 4 の健在 → 被弾 → HP 0 → 世代 6 で HP 0 → 世代 7・8 の健在 → HP 0 → 自分がオーナーに。" +
                      $"煙の有効化 {probe.SmokeOn.Count} 回・撃破 {probe.BurstOn.Count} 回・撃破の音の頭出し {probe.BurstStarts.Count} 回・走行表示の初期化 {Read<int>(effects, nameof(Effects.driveResets))} 回。");
        }

        [UnityTest]
        public IEnumerator 受ける前にStartした非オーナーは仮の最大HPを健在と見なさず最初に受けた破壊済みの状態では撃破を出さずに煙だけを出す()
        {
            yield return Place(withPlayer: true, settings: FireSettings());
            VRCPlayerApi other = Session.SpawnRemotePlayer("B");
            GameObject clone = CloneBeforeStart(other);
            UdonBehaviour life = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Life));
            UdonBehaviour effects = YakimaTankRuntimeValues.FindBehaviour(clone, typeof(Effects));
            DestroyedProbe probe = DestroyedOf(clone);

            yield return StartClone();
            yield return null;
            Assert.That(Read<int>(life, nameof(Life.health)), Is.EqualTo(100), "Start の仮の最大 HP でない（判定にならない）");
            AssertDestroyedShown(probe, effects, false, 0, 0, 0, "受ける前の Start（仮の最大 HP）");

            // 仮の値と同じ世代 0 で HP 0 を受ける。仮の最大 HP を見届けた健在にしていれば、ここで撃破を出す。
            float now = Time.realtimeSinceStartup;
            InjectLife(life, now, 0, 0, new int[0], new int[0]);
            AssertDestroyedShown(probe, effects, true, 1, 0, 1, "Start の後に初回が世代 0 で HP 0");
            yield return null;
            InjectLife(life, now + 0.1f, 0, 0, new int[0], new int[0]);
            yield return null;
            AssertDestroyedShown(probe, effects, true, 1, 0, 1, "同じ世代で HP 0 → HP 0");
            AssertDestroyedSounds(probe, true, 0, "同じ世代で HP 0 → HP 0");
            Debug.Log($"[S6] 受ける前に Start：仮の最大 HP → 世代 0 で HP 0 → 同じ世代で HP 0。煙の有効化 {probe.SmokeOn.Count} 回・撃破 {probe.BurstOn.Count} 回・" +
                      $"走行表示の初期化 {Read<int>(effects, nameof(Effects.driveResets))} 回。");
        }
    }
}
