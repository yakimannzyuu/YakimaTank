using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>転輪を決まった形の階層から拾う処理と、それを設定に書く Writer の経路。</summary>
    public class YakimaTankWheelPickerTests
    {
        private Scene _scene;
        private Transform _root;
        private TestWorkspace _workspace;

        [SetUp]
        public void SetUp()
        {
            _scene = EditorSceneManager.NewPreviewScene();
            _root = Node("Tank", null);
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.ClosePreviewScene(_scene);
            _workspace?.Dispose();
            _workspace = null;
        }

        private Transform Node(string name, Transform parent)
        {
            GameObject node = ObjectFactory.CreateGameObject(_scene, HideFlags.None, name);
            node.transform.SetParent(parent, false);
            return node.transform;
        }

        private Transform WheelsRoot(Transform parent = null)
        {
            return Node(YakimaTankWheelPicker.RootName, parent ?? _root);
        }

        /// <summary>サスペンションを 1 つ足し、その下に輪ではない部位と輪を置く。返すのは輪。</summary>
        private Transform Suspension(Transform wheelsRoot, string name, string wheel = "Wheel")
        {
            Transform suspension = Node(name, wheelsRoot);
            Node("TrackTarget", suspension);
            return Node(wheel, suspension);
        }

        private bool Pick(out Transform[] left, out Transform[] right, out string reason)
        {
            return YakimaTankWheelPicker.TryPick(_root, out left, out right, out reason);
        }

        [Test]
        public void WheelsRootの下の左右のサスペンションの子の輪を兄弟の並び順で拾い名前では並べ替えない()
        {
            Transform wheelsRoot = WheelsRoot();
            Transform right2 = Suspension(wheelsRoot, "RightSuspension2", "Wheel2");
            Transform left2 = Suspension(wheelsRoot, "LeftSuspension2", "Wheel2");
            Transform left10 = Suspension(wheelsRoot, "LeftSuspension10", "Wheel10");
            Transform right10 = Suspension(wheelsRoot, "RightSuspension10", "Wheel10");
            Transform left1 = Suspension(wheelsRoot, "LeftSuspension1", "Wheel1");
            Transform right1 = Suspension(wheelsRoot, "RightSuspension1", "Wheel1");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.True, reason);

            // 名前の順（1, 10, 2）でも数の順（1, 2, 10）でもなく、階層の並び順（2, 10, 1）。
            Assert.That(left, Is.EqualTo(new[] { left2, left10, left1 }));
            Assert.That(right, Is.EqualTo(new[] { right2, right10, right1 }));
        }

        [Test]
        public void 綴りがSuspentionのサスペンションからも拾う()
        {
            Transform wheelsRoot = WheelsRoot();
            Transform leftWheel = Suspension(wheelsRoot, "LeftSuspention.A");
            Transform rightWheel = Suspension(wheelsRoot, "RightSuspention.A");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.True, reason);
            Assert.That(left, Is.EqualTo(new[] { leftWheel }));
            Assert.That(right, Is.EqualTo(new[] { rightWheel }));
        }

        [Test]
        public void サスペンションの子にWheelで始まる部位が2つあれば並び順で両方拾う()
        {
            Transform wheelsRoot = WheelsRoot();
            Transform suspension = Node("LeftSuspension1", wheelsRoot);
            Transform outer = Node("WheelOuter", suspension);
            Transform inner = Node("WheelInner", suspension);
            Transform rightWheel = Suspension(wheelsRoot, "RightSuspension1");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.True, reason);
            Assert.That(left, Is.EqualTo(new[] { outer, inner }));
            Assert.That(right, Is.EqualTo(new[] { rightWheel }));
        }

        [Test]
        public void WheelsRootの直下の輪とサスペンションの孫の輪とWheelで始まらない部位は拾わない()
        {
            Transform wheelsRoot = WheelsRoot();
            Node("IdlerWheel", wheelsRoot);
            Node("Wheel", wheelsRoot);
            Transform leftWheel = Suspension(wheelsRoot, "LeftSuspension1");
            Node("Wheel", Node("Arm", leftWheel.parent));
            Node("RoadWheel", leftWheel.parent);
            Transform rightWheel = Suspension(wheelsRoot, "RightSuspension1");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.True, reason);
            Assert.That(left, Is.EqualTo(new[] { leftWheel }));
            Assert.That(right, Is.EqualTo(new[] { rightWheel }));
        }

        [Test]
        public void 名前の頭がLeftかRightでないサスペンションと大文字小文字の違う名前からは拾わない()
        {
            Transform wheelsRoot = WheelsRoot();
            Transform leftWheel = Suspension(wheelsRoot, "LeftSuspension1");
            Transform rightWheel = Suspension(wheelsRoot, "RightSuspension1");
            Suspension(wheelsRoot, "FrontSuspension1");
            Suspension(wheelsRoot, "SuspensionLeft1");
            Suspension(wheelsRoot, "leftSuspension2");
            Suspension(wheelsRoot, "RightSuspension2", "wheel");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.True, reason);
            Assert.That(left, Is.EqualTo(new[] { leftWheel }));
            Assert.That(right, Is.EqualTo(new[] { rightWheel }));
        }

        [Test]
        public void WheelsRootがルートの子でなくても1つだけなら拾う()
        {
            Transform wheelsRoot = WheelsRoot(Node("Hull", _root));
            Transform leftWheel = Suspension(wheelsRoot, "LeftSuspension1");
            Transform rightWheel = Suspension(wheelsRoot, "RightSuspension1");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.True, reason);
            Assert.That(left, Is.EqualTo(new[] { leftWheel }));
            Assert.That(right, Is.EqualTo(new[] { rightWheel }));
        }

        [Test]
        public void WheelsRootがなければ拾わずに理由を返す()
        {
            Transform other = Node("Wheels", _root);
            Suspension(other, "LeftSuspension1");
            Suspension(other, "RightSuspension1");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.False);
            Assert.That(left, Is.Empty);
            Assert.That(right, Is.Empty);
            Assert.That(reason, Does.Contain(YakimaTankWheelPicker.RootName));
        }

        [Test]
        public void WheelsRootが2つあれば拾わずに理由を返す()
        {
            foreach (Transform wheelsRoot in new[] { WheelsRoot(), WheelsRoot(Node("Hull", _root)) })
            {
                Suspension(wheelsRoot, "LeftSuspension1");
                Suspension(wheelsRoot, "RightSuspension1");
            }

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.False);
            Assert.That(left, Is.Empty);
            Assert.That(right, Is.Empty);
            Assert.That(reason, Does.Contain("2"));
        }

        [Test]
        public void 片側の輪しかなければ拾わずに理由を返す()
        {
            Transform wheelsRoot = WheelsRoot();
            Suspension(wheelsRoot, "LeftSuspension1");
            Node("RightSuspension1", wheelsRoot);

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.False);
            Assert.That(left, Is.Empty);
            Assert.That(right, Is.Empty);
            Assert.That(reason, Is.Not.Empty);
        }

        /// <summary>左右の親の直下に、起動輪・誘導輪と、names の輪を並べる。返すのは輪。</summary>
        private Transform[] SideRoot(string side, params string[] names)
        {
            Transform parent = Node("Wheels_Root." + side, _root);
            Node("DriveSprocket." + side, parent);
            Node("IdlerWheel." + side, parent);
            Transform[] wheels = names.Select(name => Node(name, parent)).ToArray();
            foreach (Transform wheel in wheels)
            {
                Node(wheel.name + "_end", wheel);
            }

            Node("Wheels_Root." + side + "_end", parent);
            return wheels;
        }

        [Test]
        public void 左右の親の直下に並ぶ形では転輪だけを兄弟の並び順で拾い親と起動輪と誘導輪と末端のボーンは拾わない()
        {
            Transform[] rightWheels = SideRoot("R", "Wheel.R.002", "Wheel.R.010", "Wheel.R.001");
            Transform[] leftWheels = SideRoot("L", "Wheel.002", "Wheel.010", "Wheel.001");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.True, reason);
            Assert.That(left, Is.EqualTo(leftWheels));
            Assert.That(right, Is.EqualTo(rightWheels));
        }

        [Test]
        public void 左右の親が片方しかないか2つあるか片方に転輪がなければ拾わずに理由を返す()
        {
            SideRoot("L", "Wheel.001");
            AssertNotPicked("Wheels_Root.R");

            Transform empty = Node("Wheels_Root.R", _root);
            AssertNotPicked("右 0");

            Node("Wheel.001", empty);
            Assert.That(Pick(out _, out _, out string reason), Is.True, reason);

            SideRoot("L", "Wheel.001");
            AssertNotPicked("Wheels_Root.L");
        }

        [Test]
        public void 両方の形があればWheelsRootの形を先に使う()
        {
            SideRoot("L", "Wheel.001");
            SideRoot("R", "Wheel.001");
            Transform wheelsRoot = WheelsRoot();
            Transform leftWheel = Suspension(wheelsRoot, "LeftSuspension1");
            Transform rightWheel = Suspension(wheelsRoot, "RightSuspension1");

            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.True, reason);
            Assert.That(left, Is.EqualTo(new[] { leftWheel }));
            Assert.That(right, Is.EqualTo(new[] { rightWheel }));
        }

        private void AssertNotPicked(string expected)
        {
            Assert.That(Pick(out Transform[] left, out Transform[] right, out string reason), Is.False);
            Assert.That(left, Is.Empty);
            Assert.That(right, Is.Empty);
            Assert.That(reason, Does.Contain(expected));
        }

        // ---- Writer の経路 ----

        /// <summary>WheelsRoot の下に、左右 2 つずつのサスペンションと輪を持つモデルを保存する。</summary>
        private GameObject SaveWheelsRootModel()
        {
            _workspace = _workspace ?? new TestWorkspace();
            Transform wheelsRoot = WheelsRoot();
            foreach (string index in new[] { "2", "1" })
            {
                Suspension(wheelsRoot, "LeftSuspension" + index);
                Suspension(wheelsRoot, "RightSuspension" + index);
            }

            return PrefabUtility.SaveAsPrefabAsset(_root.gameObject, _workspace.Folder + "/WheelsRootTank.prefab");
        }

        private static Transform[] WheelsUnder(GameObject model, params string[] suspensions)
        {
            return suspensions.Select(name => model.transform.Find($"{YakimaTankWheelPicker.RootName}/{name}/Wheel")).ToArray();
        }

        [Test]
        public void 階層から拾う指定でモデルの左右の転輪を並び順のまま設定に書いて保存する()
        {
            GameObject model = SaveWheelsRootModel();
            string path = _workspace.Folder + "/Picked.asset";

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, new SettingsRequest { ModelPath = AssetDatabase.GetAssetPath(model), PickWheels = true });

            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Notes, Has.Count.EqualTo(1), "拾ったことを知らせる");
            YakimaTankSetupSettingsV0_8 settings = TestWorkspace.Reload(AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(path));
            Assert.That(settings.modelPrefab, Is.SameAs(model));
            Assert.That(settings.leftWheels, Is.EqualTo(WheelsUnder(model, "LeftSuspension2", "LeftSuspension1")));
            Assert.That(settings.rightWheels, Is.EqualTo(WheelsUnder(model, "RightSuspension2", "RightSuspension1")));
        }

        [Test]
        public void 形に合わないモデルでは転輪を変えずに理由を返しほかの指定は書く()
        {
            _workspace = new TestWorkspace();
            GameObject model = _workspace.CreateModel();
            YakimaTankSetupSettingsV0_8 settings = _workspace.CreateSettings(model);
            Transform[] leftBefore = settings.leftWheels.ToArray();
            Transform[] rightBefore = settings.rightWheels.ToArray();
            var request = new SettingsRequest { PickWheels = true };
            request.Values[nameof(YakimaTankSetupSettingsV0_8.mass)] = 1234.0;

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(AssetDatabase.GetAssetPath(settings), request);

            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Notes, Has.Count.EqualTo(1), "拾わなかった理由を知らせる");
            Assert.That(settings.leftWheels, Is.EqualTo(leftBefore));
            Assert.That(settings.rightWheels, Is.EqualTo(rightBefore));
            Assert.That(settings.mass, Is.EqualTo(1234f));
        }

        [Test]
        public void 階層から拾う指定と転輪のパスを一緒に指定すると何も書かない()
        {
            GameObject model = SaveWheelsRootModel();
            string path = _workspace.Folder + "/Both.asset";
            var request = new SettingsRequest
            {
                ModelPath = AssetDatabase.GetAssetPath(model),
                PickWheels = true,
                LeftWheelPaths = new[] { $"{YakimaTankWheelPicker.RootName}/LeftSuspension1/Wheel" }
            };

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, request);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Errors, Is.Not.Empty);
            Assert.That(result.Notes, Is.Empty);
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.Null, "設定を作っていない");
        }

        [Test]
        public void 階層から拾う指定でもモデルがなければ何も書かない()
        {
            _workspace = new TestWorkspace();
            string path = _workspace.Folder + "/NoModel.asset";

            SettingsWriteResult result = YakimaTankSettingsWriter.Write(path, new SettingsRequest { PickWheels = true });

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Errors, Is.Not.Empty);
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.Null);
        }
    }
}
