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
using BotRow = Yakimannzyuu.YakimaTank.YakimaTankBotPanelRow;
using Driver = Yakimannzyuu.YakimaTank.YakimaTankBotDriver;
using Reset = Yakimannzyuu.YakimaTank.YakimaTankResetController;
using Sync = Yakimannzyuu.YakimaTank.YakimaTankVehicleSync;
using Weapon = Yakimannzyuu.YakimaTank.YakimaTankWeaponSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>Bot の巡回（#6 の B2）。<see cref="PlaceWithPanel"/> の 0 番の行に経路を入れて走らせる。</summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        /// <summary>走る間だけ時間を速める倍率。物理の刻み幅は変えない。</summary>
        private const float PatrolTimeScale = 4f;

        private int RouteTarget => Read<int>(BotDriver(0), nameof(Driver.routeTarget));

        private int PatrolPhase => Read<int>(BotDriver(0), nameof(Driver.patrolPhase));

        private string ShownControl => Read<string>(PanelRow(0), nameof(BotRow.shownControl));

        /// <summary>途中で失敗しても、後のテストを速い時間のままにしない。</summary>
        [TearDown]
        public void RestoreTimeScale()
        {
            Time.timeScale = 1f;
        }

        private void SetRoute(int loopStart, params Vector3[] points)
        {
            BotDriver(0).SetProgramVariable(nameof(Driver.route), points);
            BotDriver(0).SetProgramVariable(nameof(Driver.routeLoopStart), loopStart);
        }

        private static void AddUnlessLast(List<int> list, int value)
        {
            if (list.Count == 0 || list[list.Count - 1] != value)
            {
                list.Add(value);
            }
        }

        /// <summary>走っている間の見張り。採用入力の範囲と、車両の走行性能を超えないこと。</summary>
        private void AssertWithinLimits()
        {
            float throttle = Read<float>(_vehicle, nameof(YakimaTankVehicle.throttleInput));
            float steer = Read<float>(_vehicle, nameof(YakimaTankVehicle.steerInput));
            float brake = Read<float>(_vehicle, nameof(YakimaTankVehicle.brakeInput));
            Assert.That(throttle, Is.InRange(-1f, 1f), "有限でないか範囲の外");
            Assert.That(steer, Is.InRange(-1f, 1f), "有限でないか範囲の外");
            Assert.That(brake, Is.InRange(0f, 1f), "有限でないか範囲の外");
            Assert.That(ForwardSpeed, Is.InRange(-Read<float>(_vehicle, nameof(YakimaTankVehicle.maxReverseSpeed)) * 1.1f,
                Mathf.Min(Driver.CruiseSpeed + 1f, Read<float>(_vehicle, nameof(YakimaTankVehicle.maxForwardSpeed)) * 1.1f)), "速すぎる");
            Assert.That(Mathf.Abs(Body.angularVelocity.y) * Mathf.Rad2Deg, Is.LessThan(Read<float>(_vehicle, nameof(YakimaTankVehicle.maxTurnRate)) * 1.2f + 5f), "回りすぎる");
            Assert.That(_vehicleRoot.transform.up.y, Is.GreaterThan(0.7f), "ひっくり返った");
        }

        /// <summary>時間を速めて、done になるまで走らせる。seconds はゲームの時間。</summary>
        private IEnumerator Patrol(System.Func<bool> done, float seconds, string message)
        {
            float deadline = Time.time + seconds;
            Time.timeScale = PatrolTimeScale;
            while (!done())
            {
                Assert.That(Time.time, Is.LessThan(deadline),
                    $"{message}：時間内に終わらない（目標 {RouteTarget}・段階 {PatrolPhase}・位置 {Body.position}・保留 {Read<int>(BotDriver(0), nameof(Driver.holdReason))}）");
                yield return new WaitForFixedUpdate();
                AssertWithinLimits();
            }

            Time.timeScale = 1f;
        }

        private IEnumerator PatrolTo(int target, string message)
        {
            yield return Patrol(() => RouteTarget == target && ForwardSpeed > 1f, 30f, message);
            Assert.That(Read<int>(_vehicle, nameof(YakimaTankVehicle.adoptedInputSource)), Is.EqualTo(YakimaTankVehicle.InputSourceBot), message + "（入力元）");
        }

        /// <summary>保留の間は、要求も採用入力も 0 で、進み具合を捨てている。</summary>
        private void AssertPatrolHeld(int hold, int source, string message)
        {
            Assert.That(DriverHold(), Is.EqualTo(hold), message + "（保留の理由）");
            Assert.That(RouteTarget, Is.EqualTo(Driver.NoTarget), message + "（目標が残った）");
            Assert.That(PatrolPhase, Is.EqualTo(Driver.PhaseCruise), message + "（段階が残った）");
            AssertDriveRequest(0f, 0f, 0f, message);
            AssertAdopted(source, 0f, 0f, 0f, message);
        }

        [UnityTest]
        public IEnumerator 移動でも攻撃でも経路の点を順に回って周回路の始まりへ戻り撃つのは攻撃もするだけで送る入力は0のまま([Values(Bot.ModeMove, Bot.ModeAttack)] int mode)
        {
            yield return PlaceWithPanel();
            string aims = Aims();
            SetRoute(1, new Vector3(0f, 0f, 8f), new Vector3(0f, 0f, 20f), new Vector3(-12f, 0f, 20f), new Vector3(-12f, 0f, 8f));
            yield return SelectMode(mode);

            var visited = new List<int>();
            float forward = 0f;
            float left = 0f;
            yield return Patrol(() =>
            {
                AddUnlessLast(visited, RouteTarget);
                forward = Mathf.Max(forward, Read<float>(_vehicle, nameof(YakimaTankVehicle.throttleInput)));
                left = Mathf.Min(left, Read<float>(_vehicle, nameof(YakimaTankVehicle.steerInput)));
                return visited.Count(t => t == 1) == 2;
            }, 90f, "1 周");
            Assert.That(visited.Where(t => t != Driver.NoTarget), Is.EqualTo(new[] { 0, 1, 2, 3, 1 }), "回った順");
            Assert.That(forward, Is.GreaterThan(0.5f), "前進の採用入力");
            Assert.That(left, Is.LessThan(-0.5f), "左への旋回の採用入力");

            yield return PatrolTo(1, "2 周目");
            if (mode == Bot.ModeAttack)
            {
                // 敵は経路の横 30 m にいて、ずっと見えている。
                Assert.That(FireNumber, Is.GreaterThan(2), "走りながら撃たない");
                Assert.That(Read<int>(WeaponUdon, nameof(Weapon.hitCount)), Is.GreaterThan(0), "走りながら撃って 1 発も当たらない");
            }
            else
            {
                AssertAttackRequest(false, "走行中");
                Assert.That(Aims(), Is.EqualTo(aims), "照準か発射が動いた");
            }

            SyncUdon.OnPreSerialization();
            Assert.That(new[] { nameof(Sync.syncThrottle), nameof(Sync.syncSteer), nameof(Sync.syncBrake), nameof(Sync.syncEngineRpm) }.Select(n => Read<float>(SyncUdon, n)),
                Is.All.EqualTo(0f), "Bot の入力を送る値に載せた");
            yield return WaitPanel();
            Assert.That(ShownControl, Is.EqualTo(mode == Bot.ModeAttack ? "走行中・攻撃中" : "走行中"));
        }

        /// <summary>まっすぐな経路の、0 番の点から十分離れた所まで走らせる。近いままだと、0 番から始め直してもすぐ 1 番へ進み、今の位置から続けたのと見分けられない。</summary>
        private IEnumerator StartStraightPatrol()
        {
            yield return PlaceWithPanel();
            SetRoute(0, new Vector3(0f, 0f, 8f), new Vector3(0f, 0f, 90f), new Vector3(0f, 0f, 150f));
            yield return SelectMode(Bot.ModeMove);
            yield return Patrol(() => Body.position.z > 18f, 30f, "走り始め");
            Assert.That(RouteTarget, Is.EqualTo(1), "走り始め（判定にならない）");
        }

        /// <summary>再開の後の最初の目標が 1 番で、そこへ走る。</summary>
        private IEnumerator ResumesFromHere(string message)
        {
            yield return Patrol(() => RouteTarget != Driver.NoTarget, 5f, message);
            Assert.That(RouteTarget, Is.EqualTo(1), message + "：今の位置から続けない");
            yield return PatrolTo(1, message);
        }

        [UnityTest]
        public IEnumerator 巡回は走行中に向きを大きく乱されても後退せずその場で向き直って続ける()
        {
            yield return StartStraightPatrol();
            Body.velocity = Vector3.zero;
            Body.rotation = Quaternion.Euler(0f, 120f, 0f);
            yield return PhysicsSeconds(0.1f);
            Assert.That(_vehicleRoot.transform.forward.z, Is.LessThan(0f), "向きが変わらない（判定にならない）");

            float z = Body.position.z;
            int stuck = 0;
            yield return Patrol(() =>
            {
                stuck = Mathf.Max(stuck, Read<int>(BotDriver(0), nameof(Driver.stuckCount)));
                return Body.position.z > z + 5f;
            }, 30f, "向き直って進む");
            Assert.That(stuck, Is.EqualTo(0), "向き直る途中で、止まったとみなした");
        }

        [UnityTest]
        public IEnumerator 巡回はなしと有人で止まって進み具合を捨て戻すか降りると今の位置から続け1と2の変更では途切れない()
        {
            yield return StartStraightPatrol();
            int discards = Discards;
            yield return SelectMode(Bot.ModeAttack);
            Assert.That(RouteTarget, Is.EqualTo(1), "1→2 で目標を捨てた");
            yield return SelectMode(Bot.ModeMove);
            Assert.That(RouteTarget, Is.EqualTo(1), "2→1 で目標を捨てた");
            Assert.That(Discards, Is.EqualTo(discards), "1 と 2 の変更で要求を捨てた");

            yield return SelectMode(Bot.ModeNone);
            AssertPatrolHeld(Driver.HoldModeNone, YakimaTankVehicle.InputSourceDirect, "なし");
            yield return WaitPanel();
            Assert.That(ShownControl, Is.EqualTo("停止"));
            yield return SelectMode(Bot.ModeMove);
            yield return ResumesFromHere("なしから戻した後");

            yield return Board();
            StopAdapters();
            SetControl(0f, YakimaTankControlState.GearForward, 0f, 0f);
            yield return PhysicsSeconds(0.2f);
            AssertPatrolHeld(Driver.HoldOccupied, YakimaTankVehicle.InputSourceManual, "有人");
            SetControl(1f, YakimaTankControlState.GearForward, 0f, 0f);
            yield return PhysicsSeconds(0.5f);
            AssertAdopted(YakimaTankVehicle.InputSourceManual, 1f, 0f, 0f, "有人");
            Vector3 left = Body.position;
            yield return Exit();
            yield return PhysicsSeconds(0.2f);
            Assert.That(Vector3.Distance(Body.position, left), Is.LessThan(3f), "降りた所にいない");
            yield return ResumesFromHere("降りた後");
            Assert.That(Body.position.z, Is.GreaterThan(left.z), "降りた所から先へ進まない");
        }

        [UnityTest]
        public IEnumerator 巡回は破壊で止まって復活の後に先頭から新しいモードで走り手動リセットでは全車が終えるまで止まり同じRでは途切れない()
        {
            yield return PlaceWithPanel();
            YakimaTankPlayTuning.Reapply(_vehicle, Working(w => w.respawnDelay = 1f));
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");
            SetRoute(0, new Vector3(0f, 0f, 8f), new Vector3(0f, 0f, 90f), new Vector3(0f, 0f, 150f));
            yield return SelectMode(Bot.ModeMove);
            yield return PatrolTo(1, "走り始め");

            DestroyByHits(1);
            yield return PhysicsSeconds(0.1f);
            AssertPatrolHeld(Driver.HoldDestroyed, YakimaTankVehicle.InputSourceBlocked, "破壊");
            yield return SelectMode(Bot.ModeAttack);
            yield return WaitFor(() => Health > 0, 5f);
            Assert.That(RespawnGeneration, Is.EqualTo(1), "復活しない（判定にならない）");
            yield return PatrolTo(0, "復活の後");
            yield return WaitPanel();
            Assert.That(ShownControl, Is.EqualTo("走行中・攻撃中"), "破壊中に選んだモード");
            yield return PatrolTo(1, "復活の後");

            // 相手の武器だけを A の物にして、A の状態が届くまで R=1 を未完にする。
            Session.SetOwner(a, Regions(_other)[2].gameObject);
            yield return WaitSettle();
            InjectRequest(a.playerId, 0);
            Assert.That(RequestNumber, Is.EqualTo(1), "R が進まない（判定にならない）");
            yield return PhysicsSeconds(1f);
            AssertPatrolHeld(Driver.HoldReset, YakimaTankVehicle.InputSourceBlocked, "ほかの車両が終えていない");
            Assert.That(Body.position.z, Is.LessThan(1f), "開始位置にいない");
            yield return WaitPanel();
            Assert.That(ShownControl, Is.EqualTo("保留・リセット"));
            InjectRegion(_other, 2, a.playerId, 1);
            yield return PatrolTo(0, "全車の完了の後");
            yield return PatrolTo(1, "全車の完了の後");

            // 同じ R と同じ改訂の受け直し。
            yield return GiveReset(a);
            yield return GiveBot(a);
            int discards = Discards;
            for (int count = 0; count < 3; count++)
            {
                InjectReset(1);
                ReceiveBot(BotArray(nameof(Bot.acceptedEntries)));
                yield return PhysicsSeconds(0.1f);
            }

            Assert.That(Discards, Is.EqualTo(discards), "受け直しで捨てた");
            Assert.That(RouteTarget, Is.EqualTo(1), "受け直しで目標を捨てた");
        }

        [UnityTest]
        public IEnumerator 巡回は所有者が代わるか設定の確定を失うと止まり戻ると今の位置から続けほかの人の担当でも走行中を出す()
        {
            yield return StartStraightPatrol();
            VRCPlayerApi a = Session.SpawnRemotePlayer("A");

            Session.SetOwner(a, Regions(_vehicleRoot)[2].gameObject);
            yield return PhysicsSeconds(0.1f);
            AssertPatrolHeld(Driver.HoldSplitOwnership, YakimaTankVehicle.InputSourceBlocked, "武器だけが移った");
            yield return WaitPanel();
            Assert.That(ShownControl, Is.EqualTo("保留・所有待ち"));

            yield return GiveVehicle(a, _vehicleRoot);
            AssertPatrolHeld(Driver.HoldNotOwner, YakimaTankVehicle.InputSourceNone, "前の担当");
            InjectApplied(_vehicleRoot, a.playerId, Time.realtimeSinceStartup, 0);
            yield return WaitPanel();
            Assert.That(ShownControl, Is.EqualTo("走行中"), "ほかの人の担当");
            AssertPatrolHeld(Driver.HoldNotOwner, YakimaTankVehicle.InputSourceNone, "前の担当");

            yield return GiveVehicle(Networking.LocalPlayer, _vehicleRoot);
            Assert.That(Body.position.z, Is.GreaterThan(15f), "開始位置へ戻った（判定にならない）");
            yield return ResumesFromHere("新しい担当");

            _bot.SetProgramVariable(nameof(Bot.settingsState), Bot.StateHandover);
            yield return PhysicsSeconds(0.1f);
            AssertPatrolHeld(Driver.HoldSettings, YakimaTankVehicle.InputSourceBlocked, "設定の確定を失った");
            _bot.SetProgramVariable(nameof(Bot.settingsState), Bot.StateConfirmed);
            yield return ResumesFromHere("設定が確定に戻った");
        }

        private static void Block(string name, Vector3 center, Vector3 size, Quaternion rotation)
        {
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = name;
            box.transform.SetPositionAndRotation(center, rotation);
            box.transform.localScale = size;
        }

        [UnityTest]
        public IEnumerator 壁の向こうの点へは後退と切り返しを2回試してから止まって待ち次の点へ替え押し付け続けない()
        {
            yield return PlaceWithPanel();
            Block("Wall", new Vector3(0f, 2f, 14f), new Vector3(40f, 4f, 1f), Quaternion.identity);

            // 次の点を真後ろに置くと、0 番からの線が開始位置に重なり、置いたときのわずかなずれで 1 番から始まる。
            SetRoute(0, new Vector3(0f, 0f, 40f), new Vector3(-25f, 0f, -25f));
            yield return SelectMode(Bot.ModeMove);

            var phases = new List<int>();
            float pushed = 0f;
            float longest = 0f;
            float reversed = 0f;
            yield return Patrol(() =>
            {
                if (RouteTarget == 0)
                {
                    AddUnlessLast(phases, PatrolPhase);
                }

                bool pushing = Read<float>(_vehicle, nameof(YakimaTankVehicle.throttleInput)) > 0.05f && Body.velocity.magnitude < 0.1f;
                pushed = pushing ? pushed + Time.fixedDeltaTime : 0f;
                longest = Mathf.Max(longest, pushed);
                reversed = Mathf.Min(reversed, ForwardSpeed);
                return RouteTarget == 1;
            }, 60f, "次の点へ替える");
            Assert.That(phases, Is.EqualTo(new[]
            {
                Driver.PhaseCruise, Driver.PhaseReverse, Driver.PhaseDetour, Driver.PhaseCruise, Driver.PhaseReverse, Driver.PhaseDetour, Driver.PhaseCruise, Driver.PhaseWait
            }), "段階の順");
            Assert.That(longest, Is.LessThan(Driver.StuckSeconds + 1f), "壁へ押し付けた時間");
            Assert.That(reversed, Is.LessThan(-0.5f), "後退していない");

            yield return Patrol(() => Body.position.z < -10f, 60f, "壁から離れて次の点へ向かう");
        }

        /// <summary>切り返しの後、斜めのまま壁に着いた形。向き直りが少しずつ進む間も、押している時間は数え続ける。</summary>
        [UnityTest]
        public IEnumerator 壁に着いたまま向き直っている間も押し付け続けない([Values(15f, 30f, 44f)] float yaw)
        {
            yield return PlaceWithPanel();
            Block("Wall", new Vector3(0f, 2f, 14f), new Vector3(40f, 4f, 1f), Quaternion.identity);
            SetRoute(0, new Vector3(0f, 0f, 40f), new Vector3(-25f, 0f, -25f));
            Vector3 half = BodyBox(_vehicleRoot).size * 0.5f;
            float reach = half.z * Mathf.Cos(yaw * Mathf.Deg2Rad) + half.x * Mathf.Sin(yaw * Mathf.Deg2Rad);
            Body.position = new Vector3(0f, Body.position.y, 13.5f - reach - 0.3f);
            Body.rotation = Quaternion.Euler(0f, yaw, 0f);
            Body.velocity = Vector3.zero;
            yield return PhysicsSeconds(0.2f);
            yield return SelectMode(Bot.ModeMove);

            float pushed = 0f;
            float longest = 0f;
            var trace = new List<string>();
            yield return Patrol(() =>
            {
                bool pushing = Read<float>(_vehicle, nameof(YakimaTankVehicle.throttleInput)) > 0.05f && Body.velocity.magnitude < 0.1f;
                pushed = pushing ? pushed + Time.fixedDeltaTime : 0f;
                if (pushed > longest)
                {
                    longest = pushed;
                    trace.Add($"{pushed:F2}s {_vehicleRoot.transform.eulerAngles.y:F0}度");
                }

                return PatrolPhase == Driver.PhaseReverse;
            }, 20f, "押すのをやめて後退する");
            Assert.That(longest, Is.LessThan(Driver.StuckSeconds + 1f), "壁へ押し付けた時間：" + string.Join(" ", trace.Where((_, index) => index % 10 == 0)));
        }

        [UnityTest]
        public IEnumerator 前も後ろも壁なら前進でも後退でも壁を押し続けず待つ時間を挟んで次の点へ替える()
        {
            yield return PlaceWithPanel();
            Block("Front", new Vector3(0f, 2f, 8f), new Vector3(40f, 4f, 1f), Quaternion.identity);
            Block("Back", new Vector3(0f, 2f, -8f), new Vector3(40f, 4f, 1f), Quaternion.identity);
            SetRoute(0, new Vector3(0f, 0f, 60f), new Vector3(0f, 0f, 90f));
            yield return SelectMode(Bot.ModeMove);

            var targets = new List<int>();
            bool waited = false;
            float pushed = 0f;
            float longest = 0f;
            float until = Time.time + 60f;
            yield return Patrol(() =>
            {
                AddUnlessLast(targets, RouteTarget);
                waited |= PatrolPhase == Driver.PhaseWait;
                bool pushing = Mathf.Abs(Read<float>(_vehicle, nameof(YakimaTankVehicle.throttleInput))) > 0.05f && Body.velocity.magnitude < 0.1f;
                pushed = pushing ? pushed + Time.fixedDeltaTime : 0f;
                longest = Mathf.Max(longest, pushed);
                return Time.time >= until;
            }, 70f, "前後の壁の間");
            Assert.That(Mathf.Abs(Body.position.z), Is.LessThan(8f), "壁の外へ出た（判定にならない）");
            Assert.That(waited, Is.True, "待たない");
            Assert.That(targets.Count, Is.GreaterThan(1), "次の点へ替えない");
            Assert.That(longest, Is.LessThan(Driver.StuckSeconds + 1f), "壁を押し続けた時間");
        }

        /// <summary>生成する経路が、実際の箱の間を走れること。東の盛土・西の狭路・平らな外周を通る枠を選ぶ。</summary>
        [UnityTest]
        public IEnumerator フィールドの枠から出て区切りと島に止まらずに1周する([Values("A2", "B1", "B2")] string slotName)
        {
            yield return PlaceWithPanel();
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            foreach (YakimaTankFieldPiece piece in layout.Pieces.Where(p => p.Kind != YakimaTankFieldPieceKind.Floor && Mathf.Abs(p.Center.x) < 60f))
            {
                Block(piece.Name, piece.Center, piece.Size, piece.Rotation);
            }

            YakimaTankFieldSlot slot = layout.Slots.Single(s => s.Name == slotName);
            _vehicle.SetProgramVariable(nameof(YakimaTankVehicle.spawnPosition), YakimaTankFieldLayout.At(slot.Position, SpawnHeight));
            _vehicle.SetProgramVariable(nameof(YakimaTankVehicle.spawnRotation), Quaternion.Euler(0f, slot.Yaw, 0f));
            YakimaTankPlayTuning.Reapply(_vehicle, Working(_ => { }));
            yield return PhysicsSeconds(1f);

            Vector2[] points = YakimaTankFieldPatrol.Plan(layout, slot, out int loopStart);
            SetRoute(loopStart, points.Select(p => YakimaTankFieldLayout.At(p, 0f)).ToArray());
            yield return SelectMode(Bot.ModeMove);

            var visited = new List<int>();
            yield return Patrol(() =>
            {
                AddUnlessLast(visited, RouteTarget);
                Assert.That(Read<int>(BotDriver(0), nameof(Driver.stuckCount)), Is.EqualTo(0), $"目標 {RouteTarget} の手前の {Body.position} で止まった");
                return visited.Count(t => t == loopStart) == 2;
            }, 240f, "1 周");
            Assert.That(visited.Where(t => t != Driver.NoTarget), Is.EqualTo(Enumerable.Range(0, points.Length).Append(loopStart)), "回った順");
        }
    }
}
