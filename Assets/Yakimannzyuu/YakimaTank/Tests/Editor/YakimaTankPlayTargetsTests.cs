using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.Udon;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>Scene の線と Play 中の調整が共有する、対象の車両の選択（SUP-PLY-01・SUP-OUT-01）。</summary>
    public sealed class YakimaTankPlayTargetsTests
    {
        private TestWorkspace _workspace;
        private Settings _settings;
        private Settings _other;
        private Scene _scene;
        private YakimaTankPlayTargets _targets;

        /// <summary>この設定で配置した車両 1 台だけのシーン。別の設定は、別の Prefab を生成しただけで置かない。</summary>
        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            GameObject model = _workspace.CreateModel();
            _settings = _workspace.CreateSettings(model);
            _settings.hasPlacement = true;
            TestWorkspace.Save(_settings);
            _other = _workspace.CreateSettings(model, "Other");
            _other.outputPrefabPath = _workspace.Folder + "/Other/Vehicle.prefab";
            TestWorkspace.Save(_other);
            foreach (Settings settings in new[] { _settings, _other })
            {
                SetupResult generated = YakimaTankSetupService.Generate(settings);
                Assert.That(generated.Succeeded, Is.True, generated.Error);
            }

            _scene = TestWorkspace.OpenEmptyScene();
            PlacementResult placed = YakimaTankScenePlacement.Place(_settings, _scene);
            Assert.That(placed.Succeeded, Is.True, placed.Error);
            _targets = new YakimaTankPlayTargets();
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return TestWorkspace.WaitForDelayCalls();
            TestWorkspace.OpenEmptyScene();
            _workspace.Dispose();
        }

        [Test]
        public void 同じ名前の車両を番号で区別し配置した車両を既定にして作り直した後も同じ車両を選び直す()
        {
            UdonBehaviour first = Add(_settings);
            UdonBehaviour second = Add(_settings);
            Assert.That(second.name, Is.EqualTo(first.name), "前提：同じ名前のルート");
            Refresh();
            Assert.That(_targets.All.Count, Is.EqualTo(3));
            Assert.That(_targets.All.Select(target => target.Key), Is.Unique);
            Assert.That(_targets.All.Select(target => target.Label), Is.Unique);
            Assert.That(_targets.Current.Vehicle.transform.parent.name, Is.EqualTo(YakimaTankScenePlacement.ContainerName(_settings.placementId)), "既定");

            foreach (UdonBehaviour vehicle in new[] { second, first })
            {
                _targets.Select(vehicle);
                Refresh();
                Assert.That(_targets.Current.Vehicle, Is.SameAs(vehicle));
                _targets.Reconnect();
                Refresh();
                Assert.That(_targets.Current.Vehicle, Is.SameAs(vehicle), "控えたパスから選び直す");
            }
        }

        [Test]
        public void 別のPrefabの車両は選べず設定を替えるとその設定の車両だけになる()
        {
            UdonBehaviour other = Add(_other);
            Refresh();
            Assert.That(_targets.All.Select(target => target.Vehicle), Has.No.Member(other));

            _targets.Select(other);
            Refresh();
            Assert.That(_targets.Current, Is.Null);
            Assert.That(_targets.Problem, Does.Contain("今の設定の生成 Prefab の車両ではありません"));

            _targets.Refresh(_other, 0);
            Assert.That(_targets.All.Single().Vehicle, Is.SameAs(other));
            Assert.That(_targets.Current.Vehicle, Is.SameAs(other));
        }

        [Test]
        public void 出し直した車両は元のPrefabの控えがあるときだけ選べて前の車両が消えても選んだままになる()
        {
            Refresh();
            UdonBehaviour before = _targets.Current.Vehicle;
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            GameObject clone = Object.Instantiate(prefab, before.transform.parent);
            UdonBehaviour respawned = YakimaTankRuntimeValues.FindVehicle(clone);
            Refresh();
            Assert.That(_targets.All.Select(target => target.Vehicle), Has.No.Member(respawned), "控えのない複製");

            YakimaTankPlayTuning.RememberSource(clone, prefab);
            _targets.Select(respawned);
            Object.DestroyImmediate(before.gameObject);
            Refresh();
            Assert.That(_targets.Current.Vehicle, Is.SameAs(respawned));
        }

        [Test]
        public void 選んだ車両が消えたら未選択のままにしてほかの車両へ移さない()
        {
            UdonBehaviour vehicle = Add(_settings);
            UdonBehaviour heir = Add(_settings);
            Add(_settings);
            _targets.Select(vehicle);
            Refresh();
            string key = _targets.Current.Key;
            Object.DestroyImmediate(vehicle.gameObject);
            Assert.That(_targets.HasMissing, Is.True);
            for (int count = 0; count < 2; count++)
            {
                _targets.Refresh(_settings, 0);
                Assert.That(_targets.All.Single(target => target.Vehicle == heir).Key, Is.EqualTo(key), "前提：消えた車両のパスを、残った車両が継ぐ");
                Assert.That(_targets.Current, Is.Null);
                Assert.That(_targets.Problem, Does.Contain("未選択"));
                Assert.That(_targets.All.Count, Is.EqualTo(3), "残った車両は一覧にある");

                // Play の往復か再読込。
                _targets.Remember();
                _targets.Reconnect();
            }
        }

        [Test]
        public void 調べ直す前に作り直されても消えた車両を継いだ車両や未選択からほかの車両へ移さない([Values] bool deselect)
        {
            // 同じ名前が 2 台以上残るときだけ番号が付くので、消した後にも 2 台残す。
            UdonBehaviour vehicle = Add(_settings);
            Add(_settings);
            Add(_settings);
            _targets.Select(vehicle);
            Refresh();
            if (deselect)
            {
                _targets.Select(null);
            }
            else
            {
                Object.DestroyImmediate(vehicle.gameObject);
            }

            _targets.Remember();
            _targets.Reconnect();
            Refresh();
            Assert.That(_targets.All, Is.Not.Empty);
            Assert.That(_targets.Current, Is.Null);
        }

        [Test]
        public void 調べた後に名前や並びが変わっても作り直した後に同じ車両を選び直す()
        {
            UdonBehaviour first = Add(_settings);
            UdonBehaviour second = Add(_settings);
            _targets.Select(second);
            Refresh();
            second.transform.SetSiblingIndex(first.transform.GetSiblingIndex());
            _targets.Remember();
            _targets.Reconnect();
            Refresh();
            Assert.That(_targets.Current.Vehicle, Is.SameAs(second), "並び");

            second.gameObject.name = "Renamed";
            _targets.Remember();
            _targets.Reconnect();
            Refresh();
            Assert.That(_targets.Current.Vehicle, Is.SameAs(second), "名前");
        }

        [Test]
        public void 変わらなければシーンを調べ直さず車両か生成物が変わったら調べ直す()
        {
            Refresh();
            int scans = _targets.Scans;
            _targets.Refresh(_settings, 0);
            _targets.Refresh(_settings, 0);
            Assert.That(_targets.Scans, Is.EqualTo(scans));

            _targets.Refresh(_settings, 1);
            Assert.That(_targets.Scans, Is.EqualTo(scans + 1), "生成物");
            Object.DestroyImmediate(_targets.Current.Vehicle.gameObject);
            _targets.Refresh(_settings, 1);
            Assert.That(_targets.Scans, Is.EqualTo(scans + 2), "消えた車両");
        }

        private void Refresh()
        {
            _targets.MarkStale();
            _targets.Refresh(_settings, 0);
        }

        private UdonBehaviour Add(Settings settings)
        {
            var root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(settings.outputPrefabPath), _scene);
            return YakimaTankRuntimeValues.FindVehicle(root);
        }
    }
}
