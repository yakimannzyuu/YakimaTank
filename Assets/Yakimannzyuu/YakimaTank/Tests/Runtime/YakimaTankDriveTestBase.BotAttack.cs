using System.Collections;
using System.Collections.Generic;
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
    /// Bot の攻撃（#6 の B3）。0 番の車両を Bot にして、ほかの車両を狙わせる。走ると相手との位置が変わるので、車体は止めておく（走りながらの攻撃は BotPatrol のファイル）。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        private static readonly Vector3 EnemyOffset = new Vector3(20f, 0f, 20f);

        private int AttackTarget => Read<int>(BotDriver(0), nameof(Driver.attackTarget));

        /// <summary>自分の車両と、others の車両とパネルを置く。others は自分からの位置と陣営で、先頭が _other。自分の陣営は A。</summary>
        private IEnumerator PlaceForAttack(params (Vector3 offset, int team)[] others)
        {
            yield return Place(withPlayer: true);
            var vehicles = new List<GameObject> { _vehicleRoot };
            foreach ((Vector3 offset, int _) in others)
            {
                GameObject vehicle = YakimaTankPlayTuning.Spawn(_prefab, _vehicleRoot.transform.position + offset, _vehicleRoot.transform.rotation);
                vehicles.Add(vehicle);
                if (vehicles.Count == 2)
                {
                    _other = vehicle;
                }
                else
                {
                    _extraVehicles.Add(vehicle);
                }
            }

            SpawnReset(SpawnRegistry(vehicles.ToArray()));
            yield return PhysicsSeconds(0.5f);
            yield return SpawnPanel(teams: others.Select(o => o.team).Prepend(Bot.TeamA).ToArray());
            SendBot();
            foreach (GameObject vehicle in vehicles)
            {
                BodyOf(vehicle).constraints = RigidbodyConstraints.FreezeAll;
            }

            SetRoute(0, new Vector3(0f, 0f, 60f), new Vector3(0f, 0f, 90f));
        }

        private static Rigidbody BodyOf(GameObject root)
        {
            return root.GetComponentInChildren<Rigidbody>();
        }

        private static int HealthOf(GameObject root)
        {
            return Read<int>(Regions(root)[1], nameof(Life.health));
        }

        /// <summary>最後に撃った線から、車体の箱の中心までの距離。</summary>
        private float ShotClearance(GameObject root)
        {
            BoxCollider box = BodyBox(root);
            Vector3 offset = box.transform.TransformPoint(box.center) - Read<Vector3>(WeaponUdon, nameof(Weapon.firePosition));
            return Vector3.ProjectOnPlane(offset, Read<Vector3>(WeaponUdon, nameof(Weapon.fireDirection))).magnitude;
        }

        private IEnumerator LockOn(string message, int target = 1)
        {
            yield return WaitFor(() => AttackTarget == target, 4f);
            Assert.That(AttackTarget, Is.EqualTo(target), message + "：敵を狙わない");
        }

        private IEnumerator FiresAgain(string message)
        {
            int shots = FireNumber;
            yield return WaitFor(() => FireNumber > shots, 15f);
            Assert.That(FireNumber, Is.GreaterThan(shots), message + "：撃たない");
        }

        /// <summary>seconds の間、狙わず、砲塔も発射の番号も動かない。each は毎フレーム、状態を保つために呼ぶ。</summary>
        private IEnumerator NeverAttacks(float seconds, string message, System.Action each = null)
        {
            int shots = FireNumber;
            float yaw = Read<float>(WeaponUdon, nameof(Weapon.yaw));
            float pitch = Read<float>(WeaponUdon, nameof(Weapon.pitch));
            float until = Time.time + seconds;
            while (Time.time < until)
            {
                each?.Invoke();
                yield return null;
                Assert.That(AttackTarget, Is.EqualTo(Driver.NoTarget), message + "（目標）");
                Assert.That(Flag(BotDriver(0), nameof(Driver.fireRequest)), Is.False, message + "（発射の要求）");
                Assert.That(FireNumber, Is.EqualTo(shots), message + "（撃った）");
            }

            Assert.That(Read<float>(WeaponUdon, nameof(Weapon.yaw)), Is.EqualTo(yaw), message + "（左右の照準）");
            Assert.That(Read<float>(WeaponUdon, nameof(Weapon.pitch)), Is.EqualTo(pitch), message + "（上下の照準）");
        }

        [UnityTest]
        public IEnumerator 攻撃もするなら見えている敵へ砲塔を向けて間隔を空けて撃ち当てる()
        {
            yield return PlaceForAttack((EnemyOffset, Bot.TeamB));
            yield return SelectMode(Bot.ModeAttack);
            float reload = Read<float>(WeaponUdon, nameof(Weapon.reloadTime));
            var times = new List<float>();

            // 物理の更新の途中から測ると、最初の 1 回だけ 2 フレーム分の角度になる。
            yield return null;
            float lastYaw = Read<float>(WeaponUdon, nameof(Weapon.yaw));
            float fastest = 0f;
            float deadline = Time.time + 40f;
            while (times.Count < 3)
            {
                Assert.That(Time.time, Is.LessThan(deadline), $"3 発撃たない（{times.Count} 発・目標 {AttackTarget}）");
                yield return null;
                float yaw = Read<float>(WeaponUdon, nameof(Weapon.yaw));
                fastest = Mathf.Max(fastest, Mathf.Abs(Mathf.DeltaAngle(lastYaw, yaw)) / Time.deltaTime);
                lastYaw = yaw;
                if (FireNumber <= times.Count)
                {
                    continue;
                }

                times.Add(Time.time);
                Assert.That(Read<bool>(WeaponUdon, nameof(Weapon.loaded)), Is.False, "装填が残った");
                Assert.That(yaw, Is.EqualTo(45f).Within(Driver.AimTolerance + Driver.SpreadYaw + 3f), "敵の向き");
                Assert.That(Flag(BotDriver(0), nameof(Driver.fireRequest)), Is.False, "撃った後も要求を残した");
            }

            for (int index = 1; index < times.Count; index++)
            {
                Assert.That(times[index] - times[index - 1], Is.GreaterThanOrEqualTo(Mathf.Max(reload, Driver.ShotInterval) - 0.1f), "撃つ間隔");
            }

            Assert.That(fastest, Is.LessThanOrEqualTo(Read<float>(WeaponUdon, nameof(Weapon.turretTurnRate)) * 1.05f), "砲塔の回る速さを超えた");
            yield return PhysicsSeconds(1f);
            Assert.That(Read<int>(WeaponUdon, nameof(Weapon.hitCount)), Is.GreaterThanOrEqualTo(2), "3 発のうち 2 発が当たらない");
            Assert.That(Read<int>(WeaponUdon, nameof(Weapon.lastHitVehicle)), Is.EqualTo(1));
            Assert.That(HealthOf(_other), Is.LessThan(100), "敵の HP");
            Assert.That(Health, Is.EqualTo(100), "自分の HP");
        }

        [UnityTest]
        public IEnumerator 移動だけとなしでは見えている敵も狙わず撃たない([Values(Bot.ModeNone, Bot.ModeMove)] int mode)
        {
            yield return PlaceForAttack((EnemyOffset, Bot.TeamB));
            yield return SelectMode(Bot.ModeMove);
            yield return SelectMode(mode);
            yield return NeverAttacks(6f, "モード " + mode);
            yield return SelectMode(Bot.ModeAttack);
            yield return FiresAgain("攻撃もするへ変えた（判定にならない）");
        }

        [UnityTest]
        public IEnumerator 味方と陣営の分からない車両と破壊された敵と射程の外と壁の向こうは狙わずその条件がなくなると撃つ(
            [Values("味方", "陣営不明", "破壊", "射程の外", "壁の向こう")] string reason)
        {
            Vector3 offset = reason == "射程の外" ? new Vector3(0f, 0f, Driver.AttackDistance + 5f) : EnemyOffset;
            int team = reason == "味方" ? Bot.TeamA : reason == "陣営不明" ? Bot.TeamUnknown : Bot.TeamB;
            yield return PlaceForAttack((offset, team));
            UdonBehaviour life = Regions(_other)[1];
            if (reason == "壁の向こう")
            {
                Block("Cover", _vehicleRoot.transform.position + EnemyOffset * 0.5f, new Vector3(20f, 12f, 1f), Quaternion.Euler(0f, 45f, 0f));
                yield return PhysicsSeconds(0.1f);
            }

            yield return SelectMode(Bot.ModeAttack);
            yield return NeverAttacks(6f, reason, () =>
            {
                if (reason == "破壊")
                {
                    life.SetProgramVariable(nameof(Life.health), 0);
                }
            });

            switch (reason)
            {
                case "味方":
                case "陣営不明":
                    _bot.SetProgramVariable(nameof(Bot.teamIds), new[] { Bot.TeamA, Bot.TeamB });
                    break;
                case "破壊":
                    life.SetProgramVariable(nameof(Life.health), 100);
                    break;
                case "射程の外":
                    BodyOf(_other).constraints = RigidbodyConstraints.None;
                    BodyOf(_other).position += new Vector3(0f, 0f, -20f);
                    break;
                default:
                    Object.Destroy(GameObject.Find("Cover"));
                    break;
            }

            yield return FiresAgain(reason + "でなくなった");
        }

        [UnityTest]
        public IEnumerator 近い敵から狙いその敵が破壊されると次の敵へ替え見えている間は近い敵が増えても替えない()
        {
            yield return PlaceForAttack((new Vector3(0f, 0f, 45f), Bot.TeamB), (new Vector3(25f, 0f, 0f), Bot.TeamB));
            GameObject near = _extraVehicles[0];
            yield return SelectMode(Bot.ModeAttack);
            yield return LockOn("近い敵", 2);
            Regions(near)[1].SetProgramVariable(nameof(Life.health), 0);
            yield return null;
            yield return null;
            Assert.That(AttackTarget, Is.Not.EqualTo(2), "破壊された敵を狙い続けた");
            yield return LockOn("残った敵");
            Regions(near)[1].SetProgramVariable(nameof(Life.health), 100);
            yield return PhysicsSeconds(2f);
            Assert.That(AttackTarget, Is.EqualTo(1), "見えている目標から、より近い敵へ替えた");
        }

        [UnityTest]
        public IEnumerator 一番近い敵が壁の向こうなら見えている次の敵を狙う()
        {
            yield return PlaceForAttack((new Vector3(0f, 0f, 40f), Bot.TeamB), (new Vector3(25f, 0f, 0f), Bot.TeamB));
            Block("Cover", _vehicleRoot.transform.position + new Vector3(12f, 0f, 0f), new Vector3(1f, 12f, 16f), Quaternion.identity);
            yield return PhysicsSeconds(0.1f);
            yield return SelectMode(Bot.ModeAttack);
            yield return LockOn("見えている敵");
            yield return FiresAgain("見えている敵");
            Assert.That(HealthOf(_extraVehicles[0]), Is.EqualTo(100), "壁の向こうの敵に当てた");
        }

        [UnityTest]
        public IEnumerator 敵との間に味方がいる間は撃たず味方が線の近くを離れると撃つ([Values(0f, 2.5f)] float side)
        {
            yield return PlaceForAttack((new Vector3(0f, 0f, 45f), Bot.TeamB), (new Vector3(side, 0f, 20f), Bot.TeamA));
            GameObject ally = _extraVehicles[0];
            yield return SelectMode(Bot.ModeAttack);
            if (side > 0f)
            {
                yield return LockOn("味方の横に見えている敵（判定にならない）");
            }

            float until = Time.time + 8f;
            while (Time.time < until)
            {
                yield return null;
                if (side == 0f)
                {
                    Assert.That(FireNumber, Is.EqualTo(0), "味方の後ろの敵へ撃った");
                }
                else if (FireNumber > 0)
                {
                    // ずれを引き直して味方から十分に離れた線なら撃ってよい。
                    Assert.That(ShotClearance(ally), Is.GreaterThan(BodyBox(ally).size.magnitude * 0.5f - 0.1f), "味方の近くを通る線で撃った");
                }
            }

            Assert.That(HealthOf(ally), Is.EqualTo(100), "味方に当てた");

            BodyOf(ally).constraints = RigidbodyConstraints.None;
            BodyOf(ally).position += new Vector3(20f, 0f, 0f);
            yield return FiresAgain("味方が離れた");
            yield return PhysicsSeconds(1f);
            Assert.That(HealthOf(ally), Is.EqualTo(100), "味方に当てた");
        }

        [UnityTest]
        public IEnumerator 近い敵を味方のために撃てないままなら見えているほかの敵へ回す()
        {
            yield return PlaceForAttack((new Vector3(0f, 0f, 40f), Bot.TeamB), (new Vector3(2.5f, 0f, 20f), Bot.TeamA), (new Vector3(-45f, 0f, 0f), Bot.TeamB));
            yield return SelectMode(Bot.ModeAttack);
            yield return LockOn("近い敵");
            yield return WaitFor(() => AttackTarget == 3, 15f);
            Assert.That(AttackTarget, Is.EqualTo(3), "ほかの敵へ回さない");
            yield return WaitFor(() => HealthOf(_extraVehicles[1]) < 100, 25f);
            Assert.That(HealthOf(_extraVehicles[1]), Is.LessThan(100), "回した先の敵に当てない");
            Assert.That(HealthOf(_extraVehicles[0]), Is.EqualTo(100), "味方に当てた");
            Assert.That(HealthOf(_other), Is.EqualTo(100), "味方の横を抜いて撃った");
        }

        /// <summary>目標の中心は見えたまま、ずれを足した砲身の向きだけが遮られる形と、目標を外れた弾の先に味方か残骸がいる形。</summary>
        [UnityTest]
        public IEnumerator 砲身の向きの手前に壁があるか目標を外れた先に味方か残骸がいれば撃たない()
        {
            yield return PlaceForAttack((new Vector3(0f, 0f, 50f), Bot.TeamB), (new Vector3(60f, 0f, -60f), Bot.TeamA));
            GameObject behind = _extraVehicles[0];
            yield return SelectMode(Bot.ModeAttack);
            yield return FiresAgain("最初");

            // 右へ大きく、上下にはほとんどずれない順番を使い、砲塔がそこへ着くまで待つ。次の発射は 4 秒先。
            int aim = Enumerable.Range(0, 4000).First(i => Driver.SpreadOf(0, i).x > 1.3f && Driver.SpreadOf(0, i).y > 0f && Driver.SpreadOf(0, i).y < 0.2f);
            UdonBehaviour driver = BotDriver(0);
            bool Confirms()
            {
                driver.SetProgramVariable(nameof(Driver.attackTarget), 1);
                driver.SetProgramVariable(nameof(Driver.aimCount), aim);
                driver.SetProgramVariable("_refusals", 0);
                return CallReturning<bool>(driver, nameof(Driver._ConfirmShot));
            }

            driver.SetProgramVariable(nameof(Driver.aimCount), aim);
            yield return PhysicsSeconds(1f);
            Assert.That(Confirms(), Is.True, "遮る物がない（判定にならない）");

            // 砲口から 15 m 先に、中心の線から 0.15 m 右より外だけを塞ぐ壁。
            Transform muzzle = Read<Transform>(WeaponUdon, nameof(Weapon.muzzle));
            Block("Edge", new Vector3(muzzle.position.x + 5.15f, 5f, muzzle.position.z + 15f), new Vector3(10f, 10f, 0.5f), Quaternion.identity);
            bool clear = Confirms();
            bool sighted = Flag(driver, "_sighted");
            Object.DestroyImmediate(GameObject.Find("Edge"));
            Assert.That(sighted, Is.True, "目標の中心まで塞いだ（判定にならない）");
            Assert.That(clear, Is.False, "手前の壁へ撃つ");
            Assert.That(Confirms(), Is.True, "壁を外した（判定にならない）");

            // 砲身の付け根と砲口の間だけの壁。中心の線と砲身の線の真ん中より右を塞ぐ。弾は砲口から出るので、弾道だけでは拾えない。
            Vector3 bore = Read<Vector3>(driver, "_boreOrigin");
            float barrel = Read<float>(driver, "_barrelLength") * 0.8f;
            Assert.That(barrel, Is.GreaterThan(0.3f), "砲身の長さがない（判定にならない）");
            Vector3 toTarget = bore + (Read<Vector3>(driver, "_targetCenter") - bore).normalized * barrel;
            Vector3 along = bore + muzzle.forward * barrel;
            Assert.That(along.x, Is.GreaterThan(toTarget.x + 0.01f), "2 本の線が分かれない（判定にならない）");
            Block("ThroughBarrel", new Vector3((toTarget.x + along.x) * 0.5f + 0.5f, bore.y, along.z), new Vector3(1f, 2f, 0.05f), Quaternion.identity);
            clear = Confirms();
            sighted = Flag(driver, "_sighted");
            Object.DestroyImmediate(GameObject.Find("ThroughBarrel"));
            Assert.That(sighted, Is.True, "目標の中心まで塞いだ（判定にならない）");
            Assert.That(clear, Is.False, "砲身が壁を貫いたまま撃つ");
            Assert.That(Confirms(), Is.True, "壁を外した（判定にならない）");

            // 許す幅のぎりぎりまで右へ向けて砲塔を止め、弾が目標の横を抜ける向きにする。
            WeaponUdon.SetProgramVariable(nameof(Weapon.turretTurnRate), 0f);
            WeaponUdon.SetProgramVariable(nameof(Weapon.yaw), Read<float>(driver, nameof(Driver.aimYawRequest)) + 1.9f);
            yield return null;
            Assert.That(Confirms(), Is.True, "先に誰もいない（判定にならない）");
            Vector3 forward = muzzle.forward;
            Bounds enemy = WorldBox(BodyBox(_other));
            float passing = muzzle.position.x + forward.x / forward.z * (enemy.min.z - muzzle.position.z);
            Assert.That(passing, Is.GreaterThan(enemy.max.x + 0.05f), "弾が目標の横を抜けない（判定にならない）");
            Vector3 aimed = muzzle.position + forward * (75f / forward.z);
            Rigidbody body = BodyOf(behind);
            body.constraints = RigidbodyConstraints.None;
            body.transform.position = new Vector3(aimed.x, body.transform.position.y, aimed.z);
            Assert.That(Confirms(), Is.False, "目標の先の味方へ撃つ");
            _bot.SetProgramVariable(nameof(Bot.teamIds), new[] { Bot.TeamA, Bot.TeamB, Bot.TeamB });
            Assert.That(Confirms(), Is.True, "先にいるのが健在の敵（判定にならない）");
            Regions(behind)[1].SetProgramVariable(nameof(Life.health), 0);
            Assert.That(Confirms(), Is.False, "目標の先の残骸へ撃つ");
        }

        /// <summary>砲身の回る中心が砲口より前にあるモデルの形。砲身の中心からは砲身の区間が分からない。</summary>
        [UnityTest]
        public IEnumerator 砲身の中心が砲口より前にあっても砲口のすぐ後ろの壁を貫いて撃たない()
        {
            yield return PlaceForAttack((EnemyOffset, Bot.TeamB));
            yield return SelectMode(Bot.ModeAttack);
            yield return FiresAgain("最初");

            Transform muzzle = Read<Transform>(WeaponUdon, nameof(Weapon.muzzle));
            Transform pivot = new GameObject("ForwardPivot").transform;
            pivot.SetParent(muzzle.parent, false);
            pivot.position = muzzle.position + muzzle.forward * 0.5f;
            WeaponUdon.SetProgramVariable(nameof(Weapon.barrel), pivot);

            UdonBehaviour driver = BotDriver(0);
            yield return WaitFor(() => CallReturning<bool>(driver, nameof(Driver._ConfirmShot)), 5f);
            Assert.That(CallReturning<bool>(driver, nameof(Driver._ConfirmShot)), Is.True, "遮る物がない（判定にならない）");
            Block("BehindMuzzle", muzzle.position - muzzle.forward * 0.3f, new Vector3(1f, 2f, 0.05f), Quaternion.LookRotation(muzzle.forward));
            bool clear = CallReturning<bool>(driver, nameof(Driver._ConfirmShot));
            Object.DestroyImmediate(GameObject.Find("BehindMuzzle"));
            Assert.That(clear, Is.False, "砲身が壁を貫いたまま撃つ");
        }

        [UnityTest]
        public IEnumerator 見えなくなると発射の要求を取り消し1秒見えないままなら目標を捨てる()
        {
            yield return PlaceForAttack((EnemyOffset, Bot.TeamB));
            yield return SelectMode(Bot.ModeAttack);
            yield return FiresAgain("壁の前");
            int shots = FireNumber;
            Block("Cover", _vehicleRoot.transform.position + EnemyOffset * 0.5f, new Vector3(20f, 12f, 1f), Quaternion.Euler(0f, 45f, 0f));
            yield return PhysicsSeconds(Driver.LostSeconds + Driver.ScanInterval * 2f + 0.1f);
            Assert.That(AttackTarget, Is.EqualTo(Driver.NoTarget), "見えない敵を狙い続けた");
            yield return NeverAttacks(5f, "壁ができた後");
            Assert.That(FireNumber, Is.EqualTo(shots), "壁へ撃った");
        }

        [UnityTest]
        public IEnumerator 移動だけかなしへの変更と有人と設定の確定の喪失で目標を捨てて止まり戻ると狙い直す()
        {
            yield return PlaceForAttack((EnemyOffset, Bot.TeamB));
            yield return SelectMode(Bot.ModeAttack);
            yield return LockOn("最初");
            foreach (int mode in new[] { Bot.ModeMove, Bot.ModeNone })
            {
                yield return SelectMode(mode);
                yield return NeverAttacks(1.5f, "モード " + mode);
                yield return SelectMode(Bot.ModeAttack);
                yield return LockOn("攻撃もするへ戻した");
            }

            _bot.SetProgramVariable(nameof(Bot.settingsState), Bot.StateHandover);
            yield return null;
            yield return null;
            yield return NeverAttacks(1.5f, "設定の確定を失った");
            _bot.SetProgramVariable(nameof(Bot.settingsState), Bot.StateConfirmed);
            yield return LockOn("設定が確定に戻った");

            yield return Board();
            StopAdapters();
            SetControl(0f, YakimaTankControlState.GearForward, 0f, 0f);
            yield return PhysicsSeconds(0.2f);
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldOccupied), "有人（判定にならない）");
            Assert.That(AttackTarget, Is.EqualTo(Driver.NoTarget), "有人で目標が残った");
            int shots = FireNumber;
            yield return PhysicsSeconds(5f);
            Assert.That(FireNumber, Is.EqualTo(shots), "人が撃たないのに撃った");
            yield return Exit();
            yield return FiresAgain("降りた後");
        }

        [UnityTest]
        public IEnumerator 破壊と手動リセットで目標を捨て復活か全車の完了の後に狙い直し同じRと改訂の受け直しでは捨てない()
        {
            yield return PlaceForAttack((EnemyOffset, Bot.TeamB));
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 2f));
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return SelectMode(Bot.ModeAttack);
            yield return FiresAgain("最初");

            DestroyByHits(1);
            yield return null;
            yield return null;
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldDestroyed), "破壊（判定にならない）");
            yield return NeverAttacks(1f, "破壊");
            yield return WaitFor(() => Health > 0, 5f);
            yield return LockOn("復活の後");

            // 相手の武器だけを A の物にして、A の状態が届くまで R=1 を未完にする。
            Session.SetOwner(a, Regions(_other)[2].gameObject);
            yield return WaitSettle();
            yield return LockOn("新しい R の前");
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "R が進まない（判定にならない）");
            yield return null;
            yield return null;
            Assert.That(DriverHold(), Is.EqualTo(Driver.HoldReset), "全車が終える前（判定にならない）");
            Assert.That(Read<int>(BotDriver(0), nameof(Driver.aimCount)), Is.EqualTo(0), "照準のずれの順番を戻さない");
            yield return NeverAttacks(2f, "全車が終える前");
            InjectRegion(_other, 2, a.playerId, 1);
            yield return LockOn("全車の完了の後");

            yield return GiveReset(a);
            yield return GiveBot(a);
            int discards = Read<int>(BotDriver(0), nameof(Driver.attackDiscards));
            for (int count = 0; count < 3; count++)
            {
                InjectReset(1);
                ReceiveBot(BotArray(nameof(Bot.acceptedEntries)));
                yield return PhysicsSeconds(0.1f);
                Assert.That(AttackTarget, Is.EqualTo(1), "受け直しで目標を捨てた");
            }

            Assert.That(Read<int>(BotDriver(0), nameof(Driver.attackDiscards)), Is.EqualTo(discards), "受け直しで捨てた");
        }

        [UnityTest]
        public IEnumerator 所有者が代わると前の担当は狙いも撃ちもせず新しい担当は狙い直して撃つ間隔を取り直す()
        {
            yield return PlaceForAttack((EnemyOffset, Bot.TeamB));
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return SelectMode(Bot.ModeAttack);
            yield return LockOn("最初");

            Session.SetOwner(a, Regions(_vehicleRoot)[2].gameObject);
            yield return null;
            yield return null;
            yield return NeverAttacks(1f, "武器だけが移った");
            yield return GiveVehicle(a, _vehicleRoot);
            yield return NeverAttacks(2f, "前の担当");

            yield return GiveVehicle(Networking.LocalPlayer, _vehicleRoot);
            float taken = Time.time;
            yield return FiresAgain("新しい担当");
            Assert.That(Time.time - taken, Is.GreaterThan(Driver.ShotInterval - 0.5f), "引き継いですぐ撃った");
        }

        /// <summary>要求を作った後、武器が撃つまでの間に状態が変わった形。1 フレームの中で、1 つだけ崩して直前の確かめを呼び、戻す。</summary>
        [UnityTest]
        public IEnumerator 撃つ直前に資格か目標か見通しを失っていれば撃たない()
        {
            yield return PlaceForAttack((EnemyOffset, Bot.TeamB));
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            yield return SelectMode(Bot.ModeAttack);
            yield return FiresAgain("最初");
            yield return PhysicsSeconds(1f);

            UdonBehaviour driver = BotDriver(0);
            bool Confirms()
            {
                // 崩した状態で捨てた目標を入れ直す。目標がないだけで断ったのと見分けるため。
                driver.SetProgramVariable(nameof(Driver.attackTarget), 1);
                driver.SetProgramVariable(nameof(Driver.fireRequest), true);
                return CallReturning<bool>(driver, nameof(Driver._ConfirmShot));
            }

            void Refuses(UdonBehaviour target, string name, object value, string message)
            {
                Assert.That(Confirms(), Is.True, message + "の前（判定にならない）");
                object before = target.GetProgramVariable(name);
                target.SetProgramVariable(name, value);
                bool confirmed = Confirms();
                bool requested = Flag(driver, nameof(Driver.fireRequest));
                target.SetProgramVariable(name, before);
                Assert.That(confirmed, Is.False, message + "で撃つ");
                Assert.That(requested, Is.False, message + "で要求が残った");
            }

            Refuses(Part(typeof(YakimaTankSeat)), nameof(YakimaTankSeat.occupantId), a.playerId, "着席");
            Refuses(LifeUdon, nameof(Life.health), 0, "自分の破壊");
            Refuses(_bot, nameof(Bot.settingsState), Bot.StateHandover, "設定の未確定");
            Refuses(WeaponUdon, nameof(Weapon.isOwnerMode), false, "武器の所有の喪失");
            Refuses(SyncUdon, nameof(Sync.isOwnerMode), false, "車体の所有の喪失");
            Refuses(Regions(_other)[1], nameof(Life.health), 0, "敵の破壊");
            Refuses(_bot, nameof(Bot.teamIds), new[] { Bot.TeamA, Bot.TeamA }, "敵が味方");
            Refuses(WeaponUdon, nameof(Weapon.yaw), 90f, "照準のずれ");

            Assert.That(Confirms(), Is.True, "壁の前（判定にならない）");
            Block("Cover", _vehicleRoot.transform.position + EnemyOffset * 0.5f, new Vector3(20f, 12f, 1f), Quaternion.Euler(0f, 45f, 0f));
            Assert.That(Confirms(), Is.False, "壁の向こうへ撃つ");
            Object.DestroyImmediate(GameObject.Find("Cover"));

            // R が変わると照準のずれの順番が戻り、次の確かめの前提が崩れるので、最後にする。
            Refuses(_reset, nameof(Reset.request), Reset.Unknown, "R の未知");
        }
    }
}
