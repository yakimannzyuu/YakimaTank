using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRC.SDKBase;
using VRC.Udon;
using Yakimannzyuu.YakimaTank.Editor;
using Life = Yakimannzyuu.YakimaTank.YakimaTankLife;
using Sync = Yakimannzyuu.YakimaTank.YakimaTankVehicleSync;
using Weapon = Yakimannzyuu.YakimaTank.YakimaTankWeaponSync;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>
    /// 表示の姿勢と、砲弾が当たりを見る姿勢の一致（#6 の B3 の前）。
    /// 表示は命中用のトリガーの Transform から、当たりはコライダーへの光線から求め、フレームの終わり（描いた姿勢）で比べる。
    /// 試験の側では Physics.SyncTransforms を呼ばない。呼ぶと、砲弾が古い姿勢を見ていても一致してしまう。
    /// </summary>
    public abstract partial class YakimaTankDriveTestBase
    {
        /// <summary>ほかの人の車両で許す、表示と当たりのずれ（m）。光線の計算の丸めだけを見込む。</summary>
        private const float RemoteHitTolerance = 0.005f;

        private static UdonBehaviour[] ShellsOf(GameObject root)
        {
            return root.GetComponentsInChildren<UdonBehaviour>(true)
                .Where(b => UdonSharpEditor.UdonSharpEditorUtility.GetUdonSharpBehaviourType(b) == typeof(YakimaTankShell))
                .ToArray();
        }

        /// <summary>砲弾を直接撃つ。引数のある関数の入口は <see cref="RequestOn"/> と同じ。</summary>
        private static void LaunchShell(UdonBehaviour shell, Vector3 position, Vector3 velocity, bool counting, int reset = 0)
        {
            Assert.That(shell.GetProgramVariableType("__0_velocity__param"), Is.Not.Null, "砲弾に速度の引数の変数がない");
            shell.SetProgramVariable("__0_position__param", position);
            shell.SetProgramVariable("__0_velocity__param", velocity);
            shell.SetProgramVariable("__0_count__param", counting);
            shell.SetProgramVariable("__0_number__param", 1);
            shell.SetProgramVariable("__0_reset__param", reset);
            shell.SendCustomEvent("__0_" + nameof(YakimaTankShell._Launch));
            Assert.That(Flag(shell, nameof(YakimaTankShell.active)), Is.True, "砲弾を撃てない（判定にならない）");
        }

        /// <summary>何にも当たらない高い所に、試験の間ずっと砲弾を飛ばしておく。リセットの境界でも止まらない番号にする。</summary>
        private void KeepShellFlying()
        {
            WeaponUdon.SetProgramVariable(nameof(Weapon.shellLifetime), 1000f);
            LaunchShell(ShellsOf(_vehicleRoot)[0], new Vector3(0f, 5000f, 0f), Vector3.zero, false, 1000);
        }

        /// <summary>表示の Transform にある箱の大きさ（m）。</summary>
        private static Vector3 DisplaySize(BoxCollider box)
        {
            Vector3 size = Vector3.Scale(box.size, box.transform.lossyScale);
            return new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
        }

        /// <summary>
        /// 表示の Transform の位置・向き・大きさにある箱と光線が交わる点。
        /// 頂点を TransformPoint で写さない。軸ごとに拡大率の違う親の下で回るとゆがむが、コライダーの箱はゆがまず、姿勢でなく形の差が出るため。
        /// </summary>
        private static bool DisplayHit(BoxCollider box, Ray ray, out Vector3 point)
        {
            Vector3 center = box.transform.TransformPoint(box.center);
            Quaternion rotation = box.transform.rotation;
            Quaternion inverse = Quaternion.Inverse(rotation);
            var local = new Ray(inverse * (ray.origin - center), inverse * ray.direction);
            bool hit = new Bounds(Vector3.zero, DisplaySize(box)).IntersectRay(local, out float distance);
            point = center + rotation * local.GetPoint(distance);
            return hit;
        }

        /// <summary>車体と砲塔の命中用の箱を 3 方向の中心から外れた所で撃ち、表示の箱の面から離れた最大の距離（m）。どちらかが外れたら無限大。</summary>
        private static float HitPoseError(GameObject root)
        {
            float worst = 0f;
            foreach (BoxCollider box in HitboxesOf(root).Cast<BoxCollider>())
            {
                Vector3 center = box.transform.TransformPoint(box.center);
                Quaternion rotation = box.transform.rotation;
                Vector3 half = DisplaySize(box) * 0.5f;
                for (int axis = 0; axis < 3; axis++)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 from = half * (0.6f * side);
                        from[axis] = half[axis];
                        Vector3 normal = Vector3.zero;
                        normal[axis] = 1f;
                        Vector3 outward = rotation * normal;
                        var ray = new Ray(center + rotation * from + outward * 5f, -outward);
                        bool expected = DisplayHit(box, ray, out Vector3 point);
                        Assert.That(expected, Is.True, "表示の箱に当たらない光線（判定にならない）");
                        worst = box.Raycast(ray, out RaycastHit hit, 100f) ? Mathf.Max(worst, Vector3.Distance(hit.point, point)) : float.PositiveInfinity;
                        if (float.IsInfinity(worst))
                        {
                            return worst;
                        }
                    }
                }
            }

            return worst;
        }

        /// <summary>
        /// 入れた標本を次の Update が使ったフレームから seconds 秒の間、フレームの終わりごとに表示と当たりを比べる。
        /// moving なら、その間に表示が、ずれを見分けられるだけ動いていたことも確かめる（標本を使ったときの移動は数えない）。
        /// 動きは point の位置で測る。省くと車両の位置で測る。
        /// </summary>
        private IEnumerator WatchHitPose(float seconds, bool moving, string message, System.Func<Vector3> point = null)
        {
            point = point ?? (() => _vehicleRoot.transform.position);
            yield return null;
            Vector3 last = point();
            float fastest = 0f;
            float start = Time.realtimeSinceStartup;
            do
            {
                yield return new WaitForEndOfFrame();
                Vector3 current = point();
                float step = Vector3.Distance(current, last);
                fastest = Mathf.Max(fastest, step);
                last = current;
                Assert.That(HitPoseError(_vehicleRoot), Is.LessThan(RemoteHitTolerance), $"{message}：表示と当たりがずれた（このフレームに {step:F3} m 動いた）");
            }
            while (Time.realtimeSinceStartup - start < seconds);

            if (moving)
            {
                Assert.That(fastest, Is.GreaterThan(RemoteHitTolerance * 2f), message + "：表示が動いていない（判定にならない）");
            }
        }

        [UnityTest]
        public IEnumerator 砲弾が見る当たりは補間中も入力予測中も上限で止まった後も停止中もほかの人の車両の表示の姿勢と一致する()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            yield return GiveVehicle(b, _vehicleRoot);
            KeepShellFlying();
            int epoch = Epoch;
            Vector3 origin = Away(10f);
            var velocity = new Vector3(2f, 0f, 8f);
            var angular = new Vector3(0f, 1f, 0f);

            // 表示する時刻より後の標本を先に入れ、その間を補間させる。
            float sent = SentBeforeDisplay(0.05f);
            Inject(b.playerId, epoch, sent, origin, Quaternion.identity, velocity, false, angular: angular);
            yield return WatchHitPose(0f, false, "最初の標本");
            Inject(b.playerId, epoch, sent + 0.6f, origin + velocity * 0.6f, Quaternion.Euler(0f, 0.6f * Mathf.Rad2Deg, 0f), velocity, false, angular: angular);
            yield return WatchHitPose(0.4f, true, "補間中");
            Assert.That(SentBeforeDisplay(0f), Is.LessThan(sent + 0.6f), "補間の区間を過ぎている（判定にならない）");
            yield return WaitRealtime(0.3f);

            Inject(b.playerId, epoch + 1, SentBeforeDisplay(0.02f), origin, Quaternion.identity, new Vector3(0f, 0f, 5f), false, b.playerId,
                throttle: 1f, steer: 1f, engineRpm: Sync.MaxEngineRpm);
            Assert.That(DisplayAngularVelocity.y, Is.GreaterThan(0f), "操舵から旋回を予測していない（判定にならない）");
            yield return WatchHitPose(0.15f, true, "入力予測中");
            yield return WaitRealtime(0.3f);
            Assert.That(DisplayVelocity, Is.EqualTo(Vector3.zero), "外挿の上限を過ぎていない（判定にならない）");
            yield return WatchHitPose(0.05f, false, "上限で止まった後");

            Vector3 stopped = origin + new Vector3(3f, 0f, 4f);
            Inject(b.playerId, epoch + 1, SentBeforeDisplay(0f), stopped, StoppedRotation, Vector3.zero, true);
            yield return WatchHitPose(0.1f, false, "停止中");
            Assert.That(DistanceTo(stopped), Is.LessThan(1e-3f), "停止の標本に置かない");
        }

        [UnityTest]
        public IEnumerator 急な反転と停止とRの先着と破壊とリセットと所有者交代で予測が外れても表示と当たりは一緒に動いて同じ姿勢へ収束する()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            VRCPlayerApi c = Session.SpawnRemotePlayer("C");
            yield return GiveVehicle(b, _vehicleRoot);
            KeepShellFlying();
            UdonBehaviour sync = SyncUdon;
            UdonBehaviour life = LifeUdon;
            Transform shown = _vehicleRoot.transform;
            int epoch = Epoch + 1;
            int generation = RespawnGeneration;
            Vector3 height = Away(10f);

            void Drive(int sender, int state, Vector3 position, Quaternion rotation, float speed, float throttle, float steer, int applied)
            {
                InjectInto(sync, sender, state, SentBeforeDisplay(0.02f), position, rotation, rotation * Vector3.forward * speed, false, sender, applied: applied,
                    throttle: throttle, steer: steer, engineRpm: Sync.MaxEngineRpm);
            }

            Drive(b.playerId, epoch, height, Quaternion.identity, 6f, 1f, 0f, 0);
            yield return WatchHitPose(0.15f, true, "前進の予測");

            // 前へ予測していた車両が、実際には反対へ動き出していた。差は表示補正の上限の内なので、跳ばずに寄る。
            Vector3 before = shown.position;
            Drive(b.playerId, epoch, before + new Vector3(0.05f, 0f, -0.05f), Quaternion.Euler(0f, 2f, 0f), -4f, -1f, -1f, 0);
            float seen = Time.realtimeSinceStartup;
            yield return WatchHitPose(0f, false, "急な反転");
            float allowed = 6f * (Time.realtimeSinceStartup - seen + Time.deltaTime) + 0.03f;
            Assert.That(DistanceTo(before), Is.LessThan(allowed), "急な反転で表示が跳んだ");
            yield return WatchHitPose(0.15f, true, "急な反転");

            Vector3 halted = shown.position + new Vector3(0.04f, 0f, 0.04f);
            Inject(b.playerId, epoch, SentBeforeDisplay(0.02f), halted, shown.rotation, Vector3.zero, true);
            yield return WatchHitPose(0.7f, false, "急な停止");
            Assert.That(DistanceTo(halted), Is.LessThan(1e-3f), "停止の標本へ収束しない");

            Drive(b.playerId, epoch, halted, Quaternion.identity, 6f, 1f, 1f, 0);
            yield return WatchHitPose(0.1f, true, "破壊の前");
            InjectLife(life, SentBeforeDisplay(0f), 0, generation, new int[0], new int[0]);
            yield return WatchHitPose(0.1f, false, "破壊");
            InjectLife(life, SentBeforeDisplay(0f), 100, generation + 1, new int[0], new int[0]);
            Vector3 respawned = height + new Vector3(12f, 0f, 0f);
            Drive(b.playerId, epoch + 1, respawned, Quaternion.identity, 6f, 1f, 1f, 0);
            yield return WatchHitPose(0.1f, true, "復活");
            Assert.That(DistanceTo(respawned), Is.LessThan(2f), "復活の位置へ移らない");

            RequestOn(sync, 1);
            RequestOn(life, 1);
            yield return WatchHitPose(0.05f, false, "R の先着");
            InjectLife(life, SentBeforeDisplay(0f), 100, generation + 2, new int[0], new int[0], 1);
            Drive(b.playerId, epoch + 2, height, Quaternion.identity, 6f, 1f, -1f, 1);
            yield return WatchHitPose(0.1f, true, "リセットの直後");
            Assert.That(DistanceTo(height), Is.LessThan(2f), "リセットの位置へ移らない");

            Session.SetOwner(c, _vehicleRoot);
            yield return WatchHitPose(0.1f, false, "所有者交代の直後");
            Vector3 last = height + new Vector3(-6f, 0f, 3f);
            InjectInto(sync, c.playerId, 0, SentBeforeDisplay(0f), last, StoppedRotation, Vector3.zero, true, applied: 1);
            yield return WatchHitPose(0.1f, false, "新しいオーナーの停止");
            Assert.That(DistanceTo(last), Is.LessThan(1e-3f), "新しいオーナーの標本へ収束しない");
            Assert.That(Quaternion.Angle(shown.rotation, StoppedRotation), Is.LessThan(0.1f), "新しいオーナーの標本の向きへ収束しない");
        }

        [UnityTest]
        public IEnumerator 砲塔と砲身は寄せる途中で目標が反転してもリセットされても当たりと一緒に回り受けた角度へ収束する()
        {
            yield return Place(withPlayer: true);
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            yield return GiveVehicle(b, _vehicleRoot);
            KeepShellFlying();
            UdonBehaviour weapon = WeaponUdon;
            var turret = Read<Transform>(weapon, nameof(Weapon.turret));
            var muzzle = Read<Transform>(weapon, nameof(Weapon.muzzle));
            BoxCollider box = HitboxesOf(_vehicleRoot).Cast<BoxCollider>().Single(h => h.name == YakimaTankSetupService.TurretHitboxName);

            // 砲塔の下にメッシュのないモデルでは、生成が箱をルートに置き、砲塔と一緒に回さない。そのモデルでは、動きを砲口で測る。
            bool turns = box.transform.IsChildOf(turret);
            Assert.That(turns, Is.EqualTo(YakimaTankBounds.TryGetOwnBounds(turret, turret, out _, Read<Transform>(weapon, nameof(Weapon.barrel)))), "砲塔の命中用の箱の置き場所");

            // 既定の速さでは、1 フレームの遅れが許容差より小さくなり、ずれを見分けられない。
            weapon.SetProgramVariable(nameof(Weapon.turretTurnRate), 240f);
            Vector3 Corner() => turns ? box.transform.TransformPoint(box.center + box.size * 0.5f) : muzzle.position;
            Transform root = _vehicleRoot.transform;
            Vector3 position = root.position;

            // 軸ごとに拡大率の違う親の下で回すと、箱のコライダーが表せない形にゆがみ、姿勢だけを比べられない。親と同じ向きで拡大率 1 の入れ物へ移す。
            var upright = new GameObject("Upright").transform;
            upright.SetPositionAndRotation(turret.parent.position, turret.parent.rotation);
            upright.SetParent(root, true);
            turret.SetParent(upright, true);
            Inject(b.playerId, Epoch, SentBeforeDisplay(0f), position, Quaternion.identity, Vector3.zero, true);
            float now = Time.realtimeSinceStartup;

            void AssertAimed(float yaw, float pitch, string message)
            {
                Vector3 aim = root.InverseTransformDirection(muzzle.forward);
                Vector3 expected = Quaternion.Euler(-pitch, yaw, 0f) * Vector3.forward;
                Assert.That(Vector3.Angle(aim, expected), Is.LessThan(0.5f), message + "：砲口が受けた角度を向いていない");
                Assert.That(HitPoseError(_vehicleRoot), Is.LessThan(RemoteHitTolerance), message + "：表示と当たりがずれた");
            }

            InjectWeapon(weapon, now, 20f, 5f, true, 0, Vector3.zero, Vector3.zero);
            yield return WaitRealtime(0.1f);
            AssertAimed(20f, 5f, "最初の角度");

            InjectWeapon(weapon, now + 0.1f, 170f, 0f, true, 0, Vector3.zero, Vector3.zero);
            yield return WatchHitPose(0.25f, true, "右へ寄せる途中", Corner);
            float turned = TurretYaw(_vehicleRoot, weapon);
            Assert.That(turned, Is.GreaterThan(22f).And.LessThan(160f), "寄せる途中でない（判定にならない）");

            InjectWeapon(weapon, now + 0.2f, 0f, 8f, true, 0, Vector3.zero, Vector3.zero);
            yield return WatchHitPose(0.15f, true, "目標の反転", Corner);
            Assert.That(TurretYaw(_vehicleRoot, weapon), Is.LessThan(turned), "反転した目標へ回らない");
            yield return WatchHitPose(2f, false, "反転の後");
            AssertAimed(0f, 8f, "反転の後");

            InjectWeapon(weapon, now + 0.3f, -150f, 8f, true, 0, Vector3.zero, Vector3.zero);
            yield return WatchHitPose(0.25f, true, "リセットの前", Corner);
            RequestOn(weapon, 1);
            InjectWeapon(weapon, now + 0.4f, 0f, 0f, true, 0, Vector3.zero, Vector3.zero, 1);
            yield return WatchHitPose(1.5f, false, "リセットの後");
            AssertAimed(0f, 0f, "リセットの後");
        }

        [UnityTest]
        public IEnumerator リセットと復活と所有者交代で位置が移ったフレームから砲弾は前の位置では当たらず表示の位置の面で当たる()
        {
            yield return Place(withPlayer: true);
            PlaceTarget(20f);
            yield return PhysicsSeconds(1f);
            VRCPlayerApi b = Session.SpawnRemotePlayer("B");
            VRCPlayerApi c = Session.SpawnRemotePlayer("C");
            yield return GiveVehicle(b, _other);
            UdonBehaviour[] regions = Regions(_other);
            UdonBehaviour weapon = WeaponUdon;
            UdonBehaviour[] shells = ShellsOf(_vehicleRoot);
            BoxCollider[] boxes = HitboxesOf(_other).Cast<BoxCollider>().ToArray();
            BoxCollider hull = boxes.Single(x => x.transform.parent == _other.transform && x.name == YakimaTankSetupService.HitboxName);
            Transform shown = _other.transform;
            Vector3 near = shown.position;
            Vector3 far = near + new Vector3(0f, 0f, 30f);
            int epoch = Read<int>(regions[0], nameof(Sync.epoch));
            int generation = Read<int>(regions[1], nameof(Life.respawnGeneration));

            // 横から 1 フレームで突き抜ける砲弾。箱の中心から 8 m 離れた所から撃つ。
            Vector3 speed = Vector3.right * 5000f;
            Ray Side() => new Ray(hull.transform.TransformPoint(hull.center) - Vector3.right * 8f, Vector3.right);

            void Move(int sender, int state, Vector3 position, int applied)
            {
                InjectInto(regions[0], sender, state, Time.realtimeSinceStartup, position, Quaternion.identity, Vector3.zero, true, applied: applied);
            }

            IEnumerator ShootAcross(Vector3 target, string message)
            {
                Ray old = Side();
                Vector3 left = shown.position;
                float deadline = Time.realtimeSinceStartup + 2f;
                while (Vector3.Distance(shown.position, left) < 1f && Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                }

                // ここは、移した Update の後で LateUpdate の前。
                Assert.That(Vector3.Distance(shown.position, target), Is.LessThan(1e-3f), message + "：表示が移らない（判定にならない）");
                int hits = Read<int>(weapon, nameof(Weapon.hitCount));
                Ray fresh = Side();
                LaunchShell(shells[0], old.origin, speed, true);
                LaunchShell(shells[1], fresh.origin, speed, true);
                yield return new WaitForEndOfFrame();
                Assert.That(Flag(shells[0], nameof(YakimaTankShell.active)), Is.True, message + "：前の位置で当たった");
                Assert.That(Flag(shells[1], nameof(YakimaTankShell.active)), Is.False, message + "：見えている位置で当たらない");
                Assert.That(Read<int>(weapon, nameof(Weapon.hitCount)), Is.EqualTo(hits + 1), message + "：命中の数");
                float shortest = boxes.Min(x => DisplayHit(x, fresh, out Vector3 p) ? Vector3.Distance(p, fresh.origin) : float.PositiveInfinity);
                Assert.That(Vector3.Distance(shells[1].transform.position, fresh.GetPoint(shortest)), Is.LessThan(0.02f), message + "：表示の面で止まらない");
                shells[0].SendCustomEvent(nameof(YakimaTankShell._Stop));
            }

            RequestOn(regions[0], 1);
            Move(b.playerId, epoch + 1, far, 1);
            yield return ShootAcross(far, "リセット");

            InjectLife(regions[1], Time.realtimeSinceStartup, 0, generation, new int[2], new int[2], 1);
            yield return null;
            InjectLife(regions[1], Time.realtimeSinceStartup, 100, generation + 1, new int[2], new int[2], 1);
            Move(b.playerId, epoch + 2, near, 1);
            yield return ShootAcross(near, "復活");

            Move(c.playerId, epoch + 3, far, 1);
            Assert.That(Vector3.Distance(shown.position, near), Is.LessThan(1e-3f), "まだオーナーでない人の標本で移った（判定にならない）");
            Session.SetOwner(c, _other);
            yield return ShootAcross(far, "所有者交代");
        }

        [UnityTest]
        public IEnumerator 自分が動かす車両の当たりは表示から物理の1刻み分までしか離れず砲弾が飛んでいても走る距離は変わらない()
        {
            yield return Place(withPlayer: true);
            Vector3 start = Body.position;
            SetInput(1f, 0.3f, 0f);
            yield return PhysicsSeconds(2f);
            float alone = Vector3.Distance(Body.position, start);
            Assert.That(alone, Is.GreaterThan(1f), "走っていない（判定にならない）");

            YakimaTankPlayTuning.Reapply(_vehicle, Working(_ => { }));
            yield return PhysicsSeconds(1f);
            KeepShellFlying();
            start = Body.position;
            SetInput(1f, 0.3f, 0f);
            double begin = Time.fixedTimeAsDouble;
            while (!Elapsed(begin, 2f))
            {
                yield return new WaitForEndOfFrame();

                // 表示は物理の刻みの間を補間し、当たりは最新の刻みにある。箱の端までの距離を 6 m と見込む。
                float step = (Body.velocity.magnitude + Body.angularVelocity.magnitude * 6f) * Time.fixedDeltaTime;
                Assert.That(HitPoseError(_vehicleRoot), Is.LessThan(step * 1.5f + 0.01f), "表示と当たりが物理の 1 刻み分より離れた");
            }

            Assert.That(Vector3.Distance(Body.position, start), Is.EqualTo(alone).Within(alone * 0.1f), "砲弾が飛んでいる間、走りが変わった");
        }
    }
}
