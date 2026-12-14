using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Components;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    public class YakimaTankFieldPlacementTests
    {
        private const float Tolerance = 0.001f;

        /// <summary>坂や盛土を含めて、フィールドの箱より高い所（m）。床を探す光線をここから下ろす。</summary>
        private const float Above = 10f;

        private TestWorkspace _workspace;
        private Scene _scene;
        private Transform _spawn;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _scene = TestWorkspace.OpenEmptyScene();

            // 既存の床（管理の外）。上面は Spawn の高さで、フィールドの床はその 2 cm 上にできる。
            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ground.name = "Ground";
            ground.transform.position = new Vector3(0f, 0f, 0f);
            ground.transform.localScale = new Vector3(400f, 1f, 400f);

            // Spawn は原点からずらして回し、フィールドの座標が Spawn から決まることを確かめる。
            var world = new GameObject("VRCWorld");
            _spawn = new GameObject("Spawn").transform;
            _spawn.SetParent(world.transform, false);
            _spawn.SetPositionAndRotation(new Vector3(3f, 0.5f, -7f), Quaternion.Euler(0f, 30f, 0f));
            world.AddComponent<VRCSceneDescriptor>().spawns = new[] { _spawn };
        }

        [TearDown]
        public void TearDown()
        {
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        private Transform Managed()
        {
            return _scene.GetRootGameObjects().SingleOrDefault(g => g.name == YakimaTankScenePlacement.RootName)?.transform;
        }

        private Transform Field()
        {
            return Managed()?.Find(YakimaTankFieldPlacement.FieldName);
        }

        private static Vector3 World(FieldPlacementResult result, Vector3 local)
        {
            return result.Origin + result.Rotation * local;
        }

        private static Vector3 World(FieldPlacementResult result, Vector2 position, float height)
        {
            return World(result, YakimaTankFieldLayout.At(position, height));
        }

        private static string Snapshot(Transform root)
        {
            return string.Join("\n", root.GetComponentsInChildren<Transform>(true).Select(t =>
                YakimaTankModelPaths.GetPath(t, null) + "|" + t.position.ToString("F4") + t.rotation.ToString("F4") + t.lossyScale.ToString("F4") + "|" +
                string.Join(",", t.GetComponents<Component>().Select(c => c.GetType().Name))));
        }

        private static string Joined(IEnumerable<string> lines)
        {
            return string.Join(" / ", lines);
        }

        private PhysicsScene SyncedPhysics()
        {
            UnityEngine.Physics.SyncTransforms();
            return _scene.GetPhysicsScene();
        }

        private static Collider[] Overlap(PhysicsScene physics, Vector3 center, Vector3 half, Quaternion rotation)
        {
            var hits = new Collider[64];
            int count = physics.OverlapBox(center, half, hits, rotation, UnityEngine.Physics.AllLayers, QueryTriggerInteraction.Ignore);
            return hits.Take(count).ToArray();
        }

        [Test]
        public void 基準点があればSpawnを展望台へ移しても地形と手置きの設備を維持する()
        {
            var original = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(original.Succeeded, Is.True, original.Error);
            string before = Snapshot(Field());
            Transform anchor = new GameObject(YakimaTankFieldPlacement.OriginName).transform;
            anchor.SetParent(Managed(), false);
            anchor.SetPositionAndRotation(original.Origin, original.Rotation);
            var deck = GameObject.CreatePrimitive(PrimitiveType.Cube);
            deck.transform.position = original.Origin + Vector3.up * 11;
            deck.transform.localScale = new Vector3(20, 0.3f, 16);
            _spawn.SetPositionAndRotation(deck.transform.position + Vector3.up, Quaternion.Euler(0, 150, 0));
            var updated = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(updated.Succeeded, Is.True, updated.Error + Joined(updated.Conflicts));
            Assert.That(Snapshot(Field()), Is.EqualTo(before));
            Assert.That(deck.transform.position, Is.EqualTo(original.Origin + Vector3.up * 11));
            var duplicate = new GameObject(YakimaTankFieldPlacement.OriginName);
            duplicate.transform.SetParent(Managed(), false);
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.False);
        }

        [Test]
        public void 旧材質の地形を床と壁と坂で色分けし再更新で書き換えない()
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            foreach (var renderer in Field().GetComponentsInChildren<MeshRenderer>())
                renderer.sharedMaterial = YakimaTankFieldPlacement.DefaultMaterial();
            var result = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(result.Succeeded, Is.True, result.Error);
            Material Surface(string name) => Field().Find(name).GetComponent<MeshRenderer>().sharedMaterial;
            Assert.That(Surface("TrialEast").color.grayscale, Is.LessThan(Surface("Hill_North").color.grayscale));
            Assert.That(Surface("Hill_North").color.grayscale, Is.LessThan(Surface("TrialFloor").color.grayscale));
            Assert.That(Surface("Berm_North"), Is.SameAs(Surface("Hill_North")));
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            Field().Find("TrialEast").GetComponent<MeshRenderer>().sharedMaterial = Surface("TrialFloor");
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.False);
        }

        [Test]
        public void 旧配置は試走先に障害物があれば保ち空けば東壁を開く()
        {
            var old = YakimaTankFieldPlacement.Ensure(_scene, YakimaTankFieldLayout.CreateLegacy());
            Assert.That(old.Succeeded, Is.True);
            Transform wall = Field().Find("Wall_East");
            string before = Snapshot(Field());
            var obstacle = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obstacle.transform.position = World(old, new Vector3(330, 1, 240));
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.False);
            Assert.That(Snapshot(Field()), Is.EqualTo(before));
            Object.DestroyImmediate(obstacle);
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            Assert.That(Field().Find("Wall_East"), Is.SameAs(wall));
            Assert.That(wall.localScale.z, Is.EqualTo(48));
            Assert.That(Field().Find("TrialFloor"), Is.Not.Null);
            var again = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(again.Succeeded, Is.True, Joined(again.Conflicts));
            Assert.That(again.Created, Is.False);
        }

        [Test]
        public void 初回の更新で管理ルートの下にSpawnの右をXで前をZとして配置どおりの箱を作り見た目と当たり判定が同じ箱()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            FieldPlacementResult result = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(result.Succeeded, Is.True, result.Error + " " + Joined(result.Conflicts));
            Assert.That(result.Created, Is.True);
            Assert.That(_scene.isDirty, Is.True);
            Transform field = Field();
            Assert.That(field, Is.Not.Null);
            Assert.That(result.Field, Is.SameAs(field.gameObject));
            Vector3 expectedOrigin = _spawn.position + _spawn.right * YakimaTankFieldLayout.SpawnDistance + Vector3.up * YakimaTankFieldLayout.FloorLift;
            Assert.That(Vector3.Distance(field.position, expectedOrigin), Is.LessThan(Tolerance), "原点は Spawn の右 55 m、2 cm 上");
            Assert.That(Quaternion.Angle(field.rotation, _spawn.rotation), Is.LessThan(0.01f), "フィールドの +Z は Spawn の前");
            Assert.That(field.Cast<Transform>().Where(t => t.GetComponent<BoxCollider>() != null).Select(t => t.name), Is.EqualTo(layout.Pieces.Select(p => p.Name)));
            var lines = field.GetComponentsInChildren<LineRenderer>();
            Assert.That(lines.Length, Is.EqualTo(26));
            foreach (var line in lines)
            {
                Assert.That(line.sharedMaterial, Is.Not.Null, line.name);
                Assert.That(line.GetComponent<Collider>(), Is.Null, line.name);
            }
            for (int distance = 0; distance <= 500; distance += 50)
            {
                var tick = field.Find("Distance_" + distance).GetComponent<LineRenderer>();
                Vector3 point = tick.transform.localRotation * tick.GetPosition(0);
                Assert.That(point.z, Is.EqualTo(distance - 250).Within(Tolerance));
            }
            foreach (var circle in lines.Where(line => line.loop))
            {
                int radius = int.Parse(circle.name.Split('_')[1]);
                for (int i = 0; i < circle.positionCount; i++)
                {
                    Vector3 point = circle.transform.localRotation * circle.GetPosition(i);
                    Assert.That(new Vector2(point.x - 159, point.z).magnitude, Is.EqualTo(radius).Within(Tolerance));
                }
            }
            SyncedPhysics();
            foreach (YakimaTankFieldPiece piece in layout.Pieces)
            {
                Transform child = field.Find(piece.Name);
                Bounds visual = child.GetComponent<MeshRenderer>().bounds;
                Bounds collision = child.GetComponent<BoxCollider>().bounds;
                Assert.That(Vector3.Distance(child.position, World(result, piece.Center)), Is.LessThan(Tolerance), piece.Name);
                Assert.That(Vector3.Distance(visual.center, collision.center) + Vector3.Distance(visual.size, collision.size), Is.LessThan(Tolerance),
                    piece.Name + " の見た目と当たり判定");
            }
        }

        [Test]
        public void 更新して保存し再読込して再更新しても床と壁と管理ルートは同じ物で何も書き換えない()
        {
            string scenePath = _workspace.Folder + "/Field.unity";
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            Assert.That(EditorSceneManager.SaveScene(_scene, scenePath), Is.True);
            string snapshot = Snapshot(Managed());
            string[] ids = Managed().GetComponentsInChildren<Transform>(true).Select(t => GlobalObjectId.GetGlobalObjectIdSlow(t.gameObject).ToString()).ToArray();
            string hash = TestWorkspace.Hash(scenePath);

            _scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            FieldPlacementResult second = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(second.Succeeded, Is.True, second.Error + " " + Joined(second.Conflicts));
            Assert.That(second.Created, Is.False);
            Assert.That(second.Changes, Is.EqualTo(new[] { "変更なし（配置どおりのフィールドがある）" }));
            Assert.That(_scene.isDirty, Is.False, "書き換えていない");
            Assert.That(Snapshot(Managed()), Is.EqualTo(snapshot));
            Assert.That(Managed().GetComponentsInChildren<Transform>(true).Select(t => GlobalObjectId.GetGlobalObjectIdSlow(t.gameObject).ToString()), Is.EqualTo(ids),
                "床・壁・管理ルートは作り直さず同じ物");
            Assert.That(TestWorkspace.Hash(scenePath), Is.EqualTo(hash));
        }

        [Test]
        public void 開始位置どうしと中央の直線とSpawnとパネルへの射線は配置の判定と物理の当たり判定が一致する()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            FieldPlacementResult result = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(result.Succeeded, Is.True, result.Error);
            PhysicsScene physics = SyncedPhysics();
            var lines = new List<(string Name, Vector3 From, Vector3 To)>();
            foreach (YakimaTankFieldSlot a in layout.Slots.Where(s => s.Team == YakimaTankFieldTeam.A))
            {
                lines.AddRange(layout.Slots.Where(s => s.Team == YakimaTankFieldTeam.B).Select(b =>
                    (a.Name + "→" + b.Name, YakimaTankFieldLayout.At(a.Position, YakimaTankFieldLayout.SightHeight), YakimaTankFieldLayout.At(b.Position, YakimaTankFieldLayout.SightHeight))));
            }

            Rect central = layout.Passages.Single(p => p.Name == "CentralStraight").Area;
            lines.Add(("中央の直線", new Vector3(central.center.x, YakimaTankFieldLayout.SightHeight, central.yMin), new Vector3(central.center.x, YakimaTankFieldLayout.SightHeight, central.yMax)));
            foreach ((string target, Vector2 targetPosition) in layout.ShelterTargets())
            {
                lines.AddRange(layout.ShelterSources().Select(s =>
                    (s.Name + "→" + target, YakimaTankFieldLayout.At(s.Position, YakimaTankFieldLayout.SightHeight), YakimaTankFieldLayout.At(targetPosition, YakimaTankFieldLayout.HeadHeight))));
            }

            var mismatches = new List<string>();
            int blocked = 0;
            foreach ((string name, Vector3 from, Vector3 to) in lines)
            {
                bool expected = layout.FirstBlocker(from, to) != null;
                Vector3 start = World(result, from);
                Vector3 end = World(result, to);
                bool actual = physics.Raycast(start, (end - start).normalized, out RaycastHit hit, Vector3.Distance(start, end), UnityEngine.Physics.AllLayers, QueryTriggerInteraction.Ignore);
                blocked += expected ? 1 : 0;
                if (actual != expected)
                {
                    mismatches.Add($"{name}: 配置 {expected}、物理 {actual}");
                }
                else if (actual && !layout.Pieces.Any(p => p.Name == hit.collider.name && YakimaTankFieldLayout.SegmentHitsBox(from, to, p.Bounds)))
                {
                    mismatches.Add($"{name}: 物理で当たった {hit.collider.name} を配置の判定は通さない箱と数えていない");
                }
            }

            Assert.That(mismatches, Is.Empty, Joined(mismatches));
            Assert.That(blocked, Is.GreaterThan(0).And.LessThan(lines.Count), "切れる線と通る線の両方を確かめている");
        }

        [Test]
        public void 開始予定位置と通路と歩く道の下は平らな床で旋回の範囲と通路と歩く道に当たる物がない()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            FieldPlacementResult result = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(result.Succeeded, Is.True, result.Error);
            PhysicsScene physics = SyncedPhysics();
            var problems = new List<string>();

            void CheckFloor(string name, Vector2 position)
            {
                Vector3 start = World(result, position, Above);
                if (!physics.Raycast(start, Vector3.down, out RaycastHit hit, Above + 1f, UnityEngine.Physics.AllLayers, QueryTriggerInteraction.Ignore) ||
                    hit.collider.name != "Floor" || Mathf.Abs(hit.point.y - result.Origin.y) > Tolerance || Vector3.Dot(hit.normal, Vector3.up) < 0.9999f)
                {
                    problems.Add($"{name} の下が平らな床でない");
                }
            }

            void CheckEmpty(string name, Vector3 localCenter, Vector3 half, IEnumerable<string> allowed)
            {
                foreach (Collider hit in Overlap(physics, World(result, localCenter), half, result.Rotation).Where(h => !allowed.Contains(h.name)))
                {
                    problems.Add($"{name} に {hit.name} がある");
                }
            }

            float clear = YakimaTankFieldPlacement.Clearance;
            float height = YakimaTankFieldLayout.SightHeight - clear;
            foreach (YakimaTankFieldSlot slot in layout.Slots)
            {
                CheckFloor("開始位置 " + slot.Name, slot.Position);
                for (int i = 0; i < 8; i++)
                {
                    float angle = i * Mathf.PI / 4f;
                    CheckFloor($"開始位置 {slot.Name} の旋回の範囲", slot.Position + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * YakimaTankFieldLayout.StartClearRadius);
                }

                float r = YakimaTankFieldLayout.StartClearRadius;
                CheckEmpty("開始位置 " + slot.Name + " の旋回の範囲", YakimaTankFieldLayout.At(slot.Position, clear + height * 0.5f), new Vector3(r, height * 0.5f, r), new string[0]);
            }

            // 盛土（上面と坂）は東の通路の上を走る所なので、通路にあってよい。
            string[] berm = layout.Pieces.Where(p => p.Kind == YakimaTankFieldPieceKind.Plateau || p.Kind == YakimaTankFieldPieceKind.Ramp).Select(p => p.Name).ToArray();
            foreach (YakimaTankFieldPassage passage in layout.Passages)
            {
                Rect area = passage.Area;
                CheckFloor("通路 " + passage.Name + " の角", new Vector2(area.xMin + 0.5f, area.yMin + 0.5f));
                CheckEmpty("通路 " + passage.Name, YakimaTankFieldLayout.At(area.center, clear + height * 0.5f),
                    new Vector3(area.width * 0.5f - 0.01f, height * 0.5f, area.height * 0.5f - 0.01f), berm);
            }

            const float body = 1.8f;
            float radius = YakimaTankFieldLayout.PedestrianRadius;
            for (int index = 0; index < layout.WalkPaths.Count; index++)
            {
                Vector2[] path = layout.WalkPaths[index];
                for (int i = 0; i < path.Length; i++)
                {
                    CheckFloor($"歩く道 {index + 1} の {i + 1} 点目", path[i]);
                    if (i + 1 < path.Length)
                    {
                        Vector2 from = path[i];
                        Vector2 to = path[i + 1];
                        Vector2 along = to - from;
                        Vector3 center = YakimaTankFieldLayout.At((from + to) * 0.5f, clear + body * 0.5f);
                        Quaternion yaw = result.Rotation * Quaternion.LookRotation(new Vector3(along.x, 0f, along.y), Vector3.up);
                        foreach (Collider hit in Overlap(physics, World(result, center), new Vector3(radius, body * 0.5f, along.magnitude * 0.5f), yaw))
                        {
                            problems.Add($"歩く道 {index + 1} の {i + 1} 本目に {hit.name} がある");
                        }
                    }
                }
            }

            foreach ((string name, Vector2 position) in layout.ShelterTargets())
            {
                CheckFloor(name, position);
            }

            Assert.That(problems, Is.Empty, Joined(problems));
        }

        [Test]
        public void 両軍の出入口は人の幅なら当たる物がなく車両の幅では壁に当たる()
        {
            FieldPlacementResult result = YakimaTankFieldPlacement.Ensure(_scene);
            Assert.That(result.Succeeded, Is.True, result.Error);
            PhysicsScene physics = SyncedPhysics();
            float wallX = -YakimaTankFieldLayout.DriveWidth * 0.5f - YakimaTankFieldLayout.WallThickness * 0.5f;
            foreach (float side in new[] { -1f, 1f })
            {
                Vector3 gate = new Vector3(wallX, 1f, side * YakimaTankFieldLayout.GateZ);
                Vector3 person = new Vector3(YakimaTankFieldLayout.WallThickness, 0.9f, YakimaTankFieldLayout.PedestrianRadius);
                Vector3 vehicle = new Vector3(YakimaTankFieldLayout.WallThickness, 0.9f, YakimaTankFieldLayout.ReferenceVehicleWidth * 0.5f);

                Assert.That(Overlap(physics, World(result, gate), person, result.Rotation), Is.Empty, $"Z = {gate.z} の出入口を人が通れる");
                Assert.That(Overlap(physics, World(result, gate), vehicle, result.Rotation).Select(h => h.name), Is.Not.Empty, $"Z = {gate.z} の出入口を車両は通れない");
            }
        }

        [Test]
        public void 部品を手で動かすと変えずに止める()
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            Field().Find("Cover_West_North").position += Vector3.right;
            string snapshot = Snapshot(Managed());

            FieldPlacementResult second = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("Cover_West_North")), Is.True, Joined(second.Conflicts));
            Assert.That(second.Error, Does.Contain(YakimaTankFieldPlacement.FieldName), "作り直し方を案内する");
            Assert.That(Snapshot(Managed()), Is.EqualTo(snapshot));
        }

        [Test]
        public void 部品を足すと変えずに止める()
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            new GameObject("Extra").transform.SetParent(Field(), false);
            string snapshot = Snapshot(Managed());

            FieldPlacementResult second = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("Extra")), Is.True, Joined(second.Conflicts));
            Assert.That(Snapshot(Managed()), Is.EqualTo(snapshot));
        }

        [Test]
        public void 部品を消すと変えずに止め作り足さない()
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            Object.DestroyImmediate(Field().Find("Divider_A1").gameObject);
            string snapshot = Snapshot(Managed());

            FieldPlacementResult second = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("Divider_A1")), Is.True, Joined(second.Conflicts));
            Assert.That(Snapshot(Managed()), Is.EqualTo(snapshot));
        }

        [Test]
        public void 部品の当たり判定を手で変えると変えずに止める()
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            Field().Find("Partition").GetComponent<BoxCollider>().isTrigger = true;

            FieldPlacementResult second = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains("Partition") && c.Contains("当たり判定")), Is.True, Joined(second.Conflicts));
        }

        [Test]
        public void Spawnを動かすとフィールドの位置の食い違いで止める()
        {
            Assert.That(YakimaTankFieldPlacement.Ensure(_scene).Succeeded, Is.True);
            _spawn.position += Vector3.forward;
            string snapshot = Snapshot(Managed());

            FieldPlacementResult second = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(second.Succeeded, Is.False);
            Assert.That(second.Conflicts.Any(c => c.Contains(YakimaTankFieldPlacement.FieldName) && c.Contains("Spawn")), Is.True, Joined(second.Conflicts));
            Assert.That(Snapshot(Managed()), Is.EqualTo(snapshot));
        }

        [Test]
        public void 管理の外の物がフィールドの床の上にあると何も作らずに止める()
        {
            Assert.That(YakimaTankFieldPlacement.TryGetPose(_scene, out Vector3 origin, out Quaternion rotation, out string error), Is.True, error);
            GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.name = "UnmanagedBlock";
            block.transform.position = origin + rotation * new Vector3(0f, 1f, 0f);

            FieldPlacementResult result = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("UnmanagedBlock")), Is.True, Joined(result.Conflicts));
            Assert.That(Managed(), Is.Null, "作りかけの管理ルートもフィールドも残さない");
            Assert.That(Vector3.Distance(block.transform.position, origin + rotation * new Vector3(0f, 1f, 0f)), Is.LessThan(Tolerance), "管理の外は動かさない");
        }

        [Test]
        public void 管理の物が壁の置き場所に重なると何も作らずに止める()
        {
            Assert.That(YakimaTankFieldPlacement.TryGetPose(_scene, out Vector3 origin, out Quaternion rotation, out string error), Is.True, error);
            var managed = new GameObject(YakimaTankScenePlacement.RootName);
            GameObject vehicle = GameObject.CreatePrimitive(PrimitiveType.Cube);
            vehicle.name = "ManagedVehicle";
            vehicle.transform.SetParent(managed.transform, false);
            vehicle.transform.position = origin + rotation * new Vector3(-YakimaTankFieldLayout.DriveWidth * 0.5f, 1f, 0f);

            FieldPlacementResult result = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Conflicts.Any(c => c.Contains("ManagedVehicle") && c.Contains("Partition")), Is.True, Joined(result.Conflicts));
            Assert.That(managed.transform.Find(YakimaTankFieldPlacement.FieldName), Is.Null);
            Assert.That(managed.transform.childCount, Is.EqualTo(1));
        }

        [Test]
        public void Spawnが分からなければ何も作らない()
        {
            Object.DestroyImmediate(_scene.GetRootGameObjects().Single(g => g.name == "VRCWorld"));

            FieldPlacementResult result = YakimaTankFieldPlacement.Ensure(_scene);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Does.Contain("VRC_SceneDescriptor"));
            Assert.That(Managed(), Is.Null);
        }

        [Test]
        public void 確かめで問題が出る配置では何も作らない()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Pieces.Remove(layout.Piece("Partition"));

            FieldPlacementResult result = YakimaTankFieldPlacement.Ensure(_scene, layout);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error, Does.Contain("Spawn"));
            Assert.That(Managed(), Is.Null);
        }
    }
}
