using UnityEditor;
using UnityEngine.TestTools;
using Yakimannzyuu.YakimaTank.Editor;
using Yakimannzyuu.YakimaTank.Editor.Tests;

namespace Yakimannzyuu.YakimaTank.Tests.PlayMode
{
    /// <summary>立方体と円柱のテスト用モデルから生成した車両で、走行の判定を確かめる。</summary>
    public class YakimaTankDrivePlayModeTests : YakimaTankDriveTestBase
    {
        private const string WorkspaceName = "PlayMode";

        public YakimaTankDrivePlayModeTests() : base("YakimaTankDriveTest")
        {
        }

        public override void Setup()
        {
            base.Setup();
            var workspace = new TestWorkspace(WorkspaceName);
            YakimaTankSetupSettingsV0_8 settings = workspace.CreateSettings(workspace.CreateModel());

            // 生成の値だけで輪が回ることを確かめるため、輪を回すにして生成する（設定の既定は回さない）。
            settings.animateRoadWheels = true;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            SetupResult result = YakimaTankSetupService.Generate(settings);
            if (!result.Succeeded)
            {
                throw new System.InvalidOperationException("テスト用の車両を生成できません: " + result.Error);
            }
        }

        public override void Cleanup()
        {
            new TestWorkspace(WorkspaceName).Dispose();
            base.Cleanup();
        }

        protected override YakimaTankSetupSettingsV0_8 LoadSettings()
        {
            return AssetDatabase.LoadAssetAtPath<YakimaTankSetupSettingsV0_8>(new TestWorkspace(WorkspaceName).Folder + "/Settings.asset");
        }
    }
}
