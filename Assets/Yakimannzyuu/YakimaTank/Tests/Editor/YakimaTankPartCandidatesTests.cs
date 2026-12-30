using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>部位の候補の分け方と理由。</summary>
    public sealed class YakimaTankPartCandidatesTests
    {
        private const string LeftWheels = nameof(Settings.leftWheels);
        private const string RightWheels = nameof(Settings.rightWheels);

        private TestWorkspace _workspace;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
        }

        [TearDown]
        public void TearDown()
        {
            _workspace.Dispose();
        }

        [TestCase("Wheel", YakimaTankPartKind.RoadWheel)]
        [TestCase("L_ROADARM", YakimaTankPartKind.RoadWheel)]
        [TestCase("frontwheel01", YakimaTankPartKind.RoadWheel)]
        [TestCase("IdlerWheel", YakimaTankPartKind.ExtraWheel)]
        [TestCase("driveSPROCKET", YakimaTankPartKind.ExtraWheel)]
        [TestCase("RoadRoller", YakimaTankPartKind.ExtraWheel)]
        [TestCase("ReturnGear", YakimaTankPartKind.ExtraWheel)]
        [TestCase("Radiator", YakimaTankPartKind.None)]
        [TestCase("Axle", YakimaTankPartKind.None)]
        [TestCase("MainHull", YakimaTankPartKind.Body)]
        [TestCase("TurretRing", YakimaTankPartKind.Turret)]
        [TestCase("GunBarrel", YakimaTankPartKind.Barrel)]
        public void 名前の一部で区分し大小を区別せず両方の語を含む輪は回すだけの輪にする(string name, object kind)
        {
            Assert.That(YakimaTankPartCandidates.KindOf(name), Is.EqualTo(kind));
        }

        [TestCase(0f, 2f, YakimaTankPartSide.Center)]
        [TestCase(0.2f, 2f, YakimaTankPartSide.Center)]
        [TestCase(-0.2f, 2f, YakimaTankPartSide.Center)]
        [TestCase(0.201f, 2f, YakimaTankPartSide.Right)]
        [TestCase(-0.201f, 2f, YakimaTankPartSide.Left)]
        [TestCase(5f, 0f, YakimaTankPartSide.Center)]
        public void 中心線から幅のちょうど10パーセントまでは中央で超えると左右になり幅0はすべて中央(float x, float width, object side)
        {
            Assert.That(YakimaTankPartCandidates.SideOf(x, width), Is.EqualTo(side));
        }

        [Test]
        public void モデルの中でも幅のちょうど10パーセントの部位は中央になる()
        {
            float width = new YakimaTankPartCandidates(_workspace.CreateModel(), Vector3.zero).Width;
            GameObject model = _workspace.CreateModel("Boundary");
            model = TestWorkspace.EditModel(model, root =>
            {
                Add(root, "WheelAtEdge", new Vector3(-width * 0.1f, 0f, 0f));
                Add(root, "WheelOutside", new Vector3(-width * 0.102f, 0f, 0f));
            });

            var candidates = new YakimaTankPartCandidates(model, new Vector3(0f, 180f, 0f));

            Assert.That(candidates.Width, Is.EqualTo(width).Within(1e-4f));
            Assert.That(Info(candidates, model, "WheelAtEdge").Side, Is.EqualTo(YakimaTankPartSide.Center));
            Assert.That(Info(candidates, model, "WheelOutside").Side, Is.EqualTo(YakimaTankPartSide.Right));
        }

        [Test]
        public void 同じ名前の輪も左右に分かれて前から順に並びもう入っている輪は出ない()
        {
            GameObject model = _workspace.CreateModel();
            Settings settings = _workspace.CreateSettings(model);
            Transform[] left = settings.leftWheels;
            settings.leftWheels = new[] { left[1] };
            settings.rightWheels = new Transform[0];
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);

            Assert.That(Paths(candidates, LeftWheels, settings), Is.EqualTo(new[] { "Left/Wheel[2]", "Left/Wheel[0]" }));
            Assert.That(Paths(candidates, RightWheels, settings), Is.EqualTo(new[] { "Right/Wheel[2]", "Right/Wheel[1]", "Right/Wheel[0]" }));
        }

        [Test]
        public void 向きの補正を掛けた座標で左右と前後を決める()
        {
            GameObject model = _workspace.CreateModel();
            Settings settings = _workspace.CreateSettings(model);
            settings.leftWheels = settings.rightWheels = new Transform[0];

            var candidates = new YakimaTankPartCandidates(model, new Vector3(0f, 180f, 0f));

            Assert.That(Paths(candidates, LeftWheels, settings), Is.EqualTo(new[] { "Right/Wheel[0]", "Right/Wheel[1]", "Right/Wheel[2]" }));
        }

        [Test]
        public void 左右はメッシュの範囲で決めメッシュがなければ位置で決めて候補には出さない()
        {
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel(), root =>
            {
                // 原点は右にあり、メッシュは左にある輪。
                Transform offset = Add(root, "OffsetWheel", new Vector3(1f, 0.4f, 3f));
                root.Find("Left/Wheel").SetParent(offset, true);
                Add(root, "EmptyWheel", new Vector3(1f, 0.4f, 3f));
            });
            Settings settings = _workspace.CreateSettings(model);
            settings.leftWheels = settings.rightWheels = new Transform[0];
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);

            Assert.That(Info(candidates, model, "OffsetWheel").Side, Is.EqualTo(YakimaTankPartSide.Left));
            Assert.That(Paths(candidates, LeftWheels, settings), Does.Contain("OffsetWheel"));
            Assert.That(Info(candidates, model, "EmptyWheel").Side, Is.EqualTo(YakimaTankPartSide.Right));
            Assert.That(Paths(candidates, RightWheels, settings), Does.Not.Contain("EmptyWheel"));
            StringAssert.Contains("メッシュがない", candidates.Explain(Info(candidates, model, "EmptyWheel"), RightWheels, settings).Reason);
        }

        [Test]
        public void 親の名前に輪の語があっても部位自身の名前になければ候補にしない()
        {
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel(), root =>
            {
                root.Find("Left").name = "LeftWheelGroup";
                foreach (Transform wheel in root.Find("LeftWheelGroup"))
                {
                    wheel.name = "Disk";
                }
            });
            var settings = ScriptableObject.CreateInstance<Settings>();
            settings.modelPrefab = model;
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);

            Assert.That(Paths(candidates, LeftWheels, settings), Is.EqualTo(new[] { "LeftWheelGroup" }));
            Object.DestroyImmediate(settings);
        }

        [Test]
        public void 左右の親の直下の転輪はメッシュがなくても候補にし親と末端のボーンは候補にしない()
        {
            GameObject model = _workspace.CreateBoneWheelModel();
            Settings settings = ModelOnly(model);
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);

            Assert.That(Paths(candidates, LeftWheels, settings), Is.EqualTo(BoneWheels(TestWorkspace.LeftWheelsRootPath)));
            Assert.That(Paths(candidates, RightWheels, settings), Is.EqualTo(BoneWheels(TestWorkspace.RightWheelsRootPath)));
            Assert.That(Paths(candidates, nameof(Settings.leftExtraWheels), settings),
                Is.EqualTo(new[] { TestWorkspace.LeftWheelsRootPath + "/DriveSprocket.L", TestWorkspace.LeftWheelsRootPath + "/IdlerWheel.L" }));
            StringAssert.Contains("まとめる", candidates.Explain(Info(candidates, model, TestWorkspace.LeftWheelsRootPath), LeftWheels, settings).Reason);
            (bool isCandidate, string reason) = candidates.Explain(Info(candidates, model, TestWorkspace.LeftWheelsRootPath + "/Wheel.001"), LeftWheels, settings);
            Assert.That(isCandidate, Is.True);
            Assert.That(reason, Does.Not.Contain("メッシュがあり"));
        }

        [Test]
        public void WheelsRootの左右のサスペンションの直下でWheelで始まる部位もメッシュがなくても候補にする()
        {
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel(), root =>
            {
                Transform suspension = Add(Add(root, "WheelsRoot", Vector3.zero), "LeftSuspension1", new Vector3(-1.15f, 0.4f, 0f));
                Add(suspension, "Wheel.001", Vector3.zero);
                Add(suspension, "RoadWheel", Vector3.zero);
                Object.DestroyImmediate(root.Find("Left").gameObject);
            });
            Settings settings = ModelOnly(model);
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);

            Assert.That(Paths(candidates, LeftWheels, settings), Is.EqualTo(new[] { "WheelsRoot/LeftSuspension1/Wheel.001" }));
            StringAssert.Contains("Wheel で始まる", candidates.Explain(Info(candidates, model, "WheelsRoot/LeftSuspension1/RoadWheel"), LeftWheels, settings).Reason);
        }

        [Test]
        public void 親か子が輪の欄に入っている輪は候補から外し理由を示す()
        {
            GameObject bones = _workspace.CreateBoneWheelModel();
            Settings settings = ModelOnly(bones);
            var candidates = new YakimaTankPartCandidates(bones, Vector3.zero);
            settings.leftWheels = new[] { bones.transform.Find(TestWorkspace.LeftWheelsRootPath) };

            Assert.That(Paths(candidates, LeftWheels, settings), Is.Empty, "親が入っている");
            Assert.That(Paths(candidates, nameof(Settings.leftExtraWheels), settings), Is.Empty, "親が別の輪の欄に入っている");
            Assert.That(Paths(candidates, RightWheels, settings), Has.Length.EqualTo(3), "反対側には影響しない");
            StringAssert.Contains("leftWheels[0]",
                candidates.Explain(Info(candidates, bones, TestWorkspace.LeftWheelsRootPath + "/Wheel.001"), LeftWheels, settings).Reason);
            (IReadOnlyList<YakimaTankPartInfo> parts, string note) = candidates.ToAdd(LeftWheels, settings);
            Assert.That(parts, Is.Empty);
            Assert.That(note, Does.Contain("3 個").And.Contain(TestWorkspace.LeftWheelsRootPath));
            Assert.That(Paths(candidates, "leftWheels[0]", settings), Is.EqualTo(BoneWheels(TestWorkspace.LeftWheelsRootPath)), "親の行では、選べば親と置き換わる");

            GameObject meshes = TestWorkspace.EditModel(_workspace.CreateModel("Grouped"), root => root.Find("Left").name = "LeftWheelGroup");
            candidates = new YakimaTankPartCandidates(meshes, Vector3.zero);
            settings.modelPrefab = meshes;
            settings.leftWheels = new[] { meshes.transform.Find("LeftWheelGroup").GetChild(0) };
            Assert.That(Paths(candidates, LeftWheels, settings), Is.EqualTo(new[] { "LeftWheelGroup/Wheel[2]", "LeftWheelGroup/Wheel[1]" }), "子が入っている");
            StringAssert.Contains("子の「LeftWheelGroup/Wheel[0]」", candidates.Explain(Info(candidates, meshes, "LeftWheelGroup"), LeftWheels, settings).Reason);

            // 車体は輪ではない。車体の下に輪があるモデルでも、候補を出す。
            settings.leftWheels = new Transform[0];
            settings.body = meshes.transform;
            Assert.That(Paths(candidates, RightWheels, settings), Has.Length.EqualTo(3));
        }

        [Test]
        public void 親子の両方が候補ならまとめて入れる対象から両方を外し片方を入れれば重ならない輪だけが残る()
        {
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel(), root =>
            {
                Transform wheel = root.Find("Left").GetChild(0);
                wheel.name = "WheelA";
                Object.Instantiate(wheel, wheel).name = "WheelTire";
            });
            Settings settings = ModelOnly(model);
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);

            (IReadOnlyList<YakimaTankPartInfo> parts, string note) = candidates.ToAdd(LeftWheels, settings);
            Assert.That(parts.Select(info => info.Path), Is.EquivalentTo(new[] { "Left/Wheel[0]", "Left/Wheel[1]" }));
            Assert.That(note, Does.Contain("2 個").And.Contain("Left/WheelA"));

            settings.leftWheels = new[] { model.transform.Find("Left/WheelA") };
            Assert.That(candidates.ToAdd(LeftWheels, settings).Parts.Select(info => info.Path), Is.EquivalentTo(new[] { "Left/Wheel[0]", "Left/Wheel[1]" }));

            (parts, note) = candidates.ToAdd(RightWheels, settings);
            Assert.That(parts.Count, Is.EqualTo(3));
            Assert.That(note, Is.Null);
        }

        [Test]
        public void 砲塔の候補にはほかの組に入っている部位を出さず砲口の候補は名前から出さない()
        {
            GameObject model = _workspace.CreateModel();
            Settings settings = _workspace.CreateSettings(model);
            Transform turret = settings.FirstTurret.turret;
            Transform barrel = settings.FirstTurret.barrel;
            settings.turrets = new YakimaTankTurretEntry[0];
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);
            Assert.That(Paths(candidates, YakimaTankSetupValidator.TurretField, settings), Is.EqualTo(new[] { TestWorkspace.TurretPath }));
            Assert.That(Paths(candidates, YakimaTankSetupValidator.BarrelField, settings), Is.EqualTo(new[] { TestWorkspace.BarrelPath }));

            settings.turrets = new[] { new YakimaTankTurretEntry(), new YakimaTankTurretEntry { turret = turret, barrel = barrel } };

            Assert.That(Paths(candidates, YakimaTankSetupValidator.TurretField, settings), Is.Empty);
            Assert.That(Paths(candidates, YakimaTankSetupValidator.BarrelField, settings), Is.Empty);
            StringAssert.Contains("turrets[1].turret", candidates.Explain(candidates.Find(turret), YakimaTankSetupValidator.TurretField, settings).Reason);
            Assert.That(Paths(candidates, YakimaTankSetupValidator.MuzzleField, settings), Is.Empty);
        }

        [Test]
        public void 外した理由は区分と横位置と割り当て済みの欄をすべて示し含めた部位にも理由がある()
        {
            GameObject model = _workspace.CreateModel();
            Settings settings = _workspace.CreateSettings(model);
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);
            YakimaTankPartInfo right = candidates.Find(settings.rightWheels[0]);

            (bool isCandidate, string reason) = candidates.Explain(right, nameof(Settings.leftExtraWheels), settings);

            Assert.That(isCandidate, Is.False);
            Assert.That(reason, Does.Contain("回すだけの輪").And.Contain("右").And.Contain("rightWheels[0]"));
            Assert.That(YakimaTankPartCandidates.AssignedFields(right.Part, settings), Is.EqualTo(new[] { "rightWheels[0]" }));

            settings.rightWheels = new Transform[0];
            (isCandidate, reason) = candidates.Explain(right, RightWheels, settings);
            Assert.That(isCandidate, Is.True);
            Assert.That(reason, Is.Not.Empty);
        }

        [Test]
        public void 履帯の対象と装甲に使っている部位は割り当て済みと示すが候補からは外さない()
        {
            GameObject model = _workspace.CreateModel(withEffectParts: true);
            Settings settings = _workspace.CreateSettings(model);
            Transform hull = settings.body;
            Transform track = model.transform.Find(TestWorkspace.LeftTrackPath);
            settings.body = null;
            settings.leftTrackTarget = track.GetComponent<SkinnedMeshRenderer>();
            settings.armorZones = new[] { new YakimaTankArmorZone { part = hull } };

            Assert.That(YakimaTankPartCandidates.AssignedFields(track, settings), Is.EqualTo(new[] { "leftTrackTarget" }));
            Assert.That(YakimaTankPartCandidates.AssignedFields(hull, settings), Is.EqualTo(new[] { "armorZones[0].part" }));
            Assert.That(Paths(new YakimaTankPartCandidates(model, Vector3.zero), nameof(Settings.body), settings), Is.EqualTo(new[] { "Hull" }));
        }

        [Test]
        public void パスは同名の兄弟と予約文字を含む名前でも元の部位に戻り解けないパスは理由を返す()
        {
            GameObject model = TestWorkspace.EditModel(_workspace.CreateModel(), root => Add(root, "Odd/Name[0]", Vector3.zero));
            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);

            foreach (YakimaTankPartInfo info in candidates.Parts.Where(info => info.Path.Length > 0))
            {
                Assert.That(candidates.TryFind(info.Path + "\n", out YakimaTankPartInfo found, out string error), Is.True, error);
                Assert.That(found, Is.SameAs(info), info.Path);
            }

            foreach (string path in new[] { "", "Left/Wheel", "Left/Wheel[9]", "NoSuchPart", "leftWheels[1]" })
            {
                Assert.That(candidates.TryFind(path, out YakimaTankPartInfo found, out string error), Is.False, path);
                Assert.That(found, Is.Null, path);
                Assert.That(error, Is.Not.Empty, path);
            }
        }

        [Test]
        public void 候補と理由とパスを調べるだけでは設定に書かない()
        {
            GameObject model = _workspace.CreateModel();
            Settings settings = _workspace.CreateSettings(model);
            settings.leftWheels = new Transform[0];
            settings.turrets = new YakimaTankTurretEntry[0];
            string path = TestWorkspace.Save(settings);
            string before = TestWorkspace.Hash(path);
            string json = EditorJsonUtility.ToJson(settings);

            var candidates = new YakimaTankPartCandidates(model, Vector3.zero);
            Assert.That(candidates.For(LeftWheels, settings).Count, Is.EqualTo(3));
            foreach (YakimaTankPartInfo info in candidates.Parts)
            {
                candidates.Explain(info, LeftWheels, settings);
                candidates.TryFind(info.Path, out _, out _);
                Assert.That(YakimaTankPartPicker.Text(info), Does.StartWith(info.DisplayPath));
            }

            Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(json));
            Assert.That(EditorUtility.IsDirty(settings), Is.False);
            Assert.That(TestWorkspace.Hash(path), Is.EqualTo(before));
        }

        private Settings ModelOnly(GameObject model)
        {
            var settings = ScriptableObject.CreateInstance<Settings>();
            settings.modelPrefab = model;
            AssetDatabase.CreateAsset(settings, _workspace.Folder + "/ModelOnly.asset");
            return settings;
        }

        private static string[] BoneWheels(string parent)
        {
            return new[] { parent + "/Wheel.001", parent + "/Wheel.002", parent + "/Wheel.003" };
        }

        private static Transform Add(Transform parent, string name, Vector3 position)
        {
            Transform added = new GameObject(name).transform;
            added.SetParent(parent, false);
            added.localPosition = position;
            return added;
        }

        private static YakimaTankPartInfo Info(YakimaTankPartCandidates candidates, GameObject model, string path)
        {
            return candidates.Find(model.transform.Find(path));
        }

        private static string[] Paths(YakimaTankPartCandidates candidates, string field, Settings settings)
        {
            return candidates.For(field, settings).Select(info => info.Path).ToArray();
        }
    }
}
