using System.Collections.Generic;
using System.IO;
using System.Linq;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VRC.SDKBase;
using VRC.Udon;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public sealed class ResetPanelResult
    {
        public bool Succeeded;
        public string Error;

        /// <summary>この呼び出しでパネルを置いた（false なら前からあったパネルをそのまま使った）。</summary>
        public bool Created;

        public GameObject Panel;
        public YakimaTankResetController Controller;
        public readonly List<string> Changes = new List<string>();

        /// <summary>置いた後の確かめ（<see cref="YakimaTankSceneRegistry.Check"/>）で見つけた所。1 つでもあれば失敗。</summary>
        public readonly List<string> Problems = new List<string>();
    }

    /// <summary>
    /// 開発ワールドの管理パネル（#7 SPEC §2）。管理用のルートの下に 1 枚だけ置き、共通操作欄に全車両リセットのボタンを 1 個置く。
    /// #6 の車両ごとの行は、共通操作欄の下に場所だけ空けておく。行と行の後ろの板は <see cref="YakimaTankBotPanelPlacement"/> が置き、ここでは触れない。
    /// 利用者のウィンドウの「配置」では置かない（製品の車両はボタンなしで動く）。
    /// 置いた後に、一覧・参照・開始姿勢と受付を確かめる（R1 から繰り越した、ボタンの配置での検査）。シーンの保存は呼び出し側が行う。
    /// 2 回目以降は置き直さない。受付の一覧の参照だけ、一覧を作り直したときのために入れ直す。手で変えた部品は直さずに、確かめで止める。
    /// </summary>
    public static class YakimaTankResetPanelPlacement
    {
        public const string PanelName = "YakimaTankResetPanel";
        public const string CommonName = "Common";
        public const string ButtonName = "ResetButton";
        public const string StatusName = "Status";
        public const string VehicleRowsName = "VehicleRows";

        /// <summary>Interact の案内の文字（VRChat の UI が出すので日本語でよい）。</summary>
        public const string InteractText = "全車両をリセット";

        /// <summary>ボタンの面の文字。</summary>
        public const string ButtonLabel = "全車両リセット";

        /// <summary>表示を日本語にする前に置いたパネルの文字。手で変えた文字と見分けて、これだけを置き換える。</summary>
        internal const string OldButtonLabel = "RESET ALL VEHICLES";

        /// <summary>パネルの中の、車両ごとの行の場所の位置（m）。</summary>
        internal static readonly Vector3 VehicleRowsPosition = new Vector3(0f, 1.0f, 0f);

        /// <summary>Spawn から右へ離す距離（m）。車両は Spawn の前方に置くので、その横にして、帰還地点・走路・射線から外す。</summary>
        public const float SpawnSideOffset = 2.5f;

        /// <summary>ボタンの面の大きさ（m）。押す当たり判定も同じ大きさにし、文字はこの面の中に置く（SPEC §2 の押下範囲）。</summary>
        public static readonly Vector3 ButtonSize = new Vector3(1.1f, 0.25f, 0.06f);

        /// <summary>UI の Canvas の 1 単位の大きさ（m）。細かくして、小さな文字もにじませない。</summary>
        internal const float CanvasScale = 0.001f;

        private const string LabelName = "Label";
        private const string PanelFontGuid = "5057cbf2d5d34fedbf56142c258911d8";
        internal const string MissingPanelFont = "管理パネルのフォント（AsebiMin-Light.otf）を読み込めません。パッケージを入れ直すか、フォントを指定してください。";

        private static readonly string[] MaterialNames ={ "Board", "Bar", "Frame" };

        /// <summary>font を省いた場合は、新しい文字と Unity 標準フォントの文字に馬酔木明朝を使う。</summary>
        public static ResetPanelResult Ensure(Scene scene, Font font = null)
        {
            var result = new ResetPanelResult();
            if (!scene.IsValid() || !scene.isLoaded)
            {
                result.Error = "シーンが読み込まれていません。";
                return result;
            }

            List<GameObject> roots = scene.GetRootGameObjects().Where(g => g.name == YakimaTankScenePlacement.RootName).ToList();
            List<YakimaTankVehicleRegistry> registries = YakimaTankSceneRegistry.FindRegistries(scene);
            if (roots.Count != 1 || registries.Count == 0)
            {
                result.Error = "車両の配置か一覧がないので、全車両リセットのパネルを置けません。先に車両を置いてください。";
                return result;
            }

            Transform managed = roots[0].transform;
            List<Transform> panels = managed.Cast<Transform>().Where(t => t.name == PanelName).ToList();
            if (panels.Count > 1)
            {
                result.Error = $"全車両リセットのパネルが {panels.Count} 枚あります。変えずに止めました。";
                return result;
            }

            Transform panel = panels.FirstOrDefault();
            List<YakimaTankResetController> outside = YakimaTankSceneRegistry.FindResetControllers(scene)
                .Where(c => panel == null || !c.transform.IsChildOf(panel))
                .ToList();
            if (outside.Count > 0)
            {
                result.Error = "管理のパネルの外に全車両リセットの受付があります。変えずに止めました: " + string.Join(", ", outside.Select(c => c.name));
                return result;
            }

            Font panelFont = font != null ? font : LoadPanelFont();
            if (panelFont == null)
            {
                result.Error = MissingPanelFont;
                return result;
            }

            if (panel == null)
            {
                if (!YakimaTankScenePlacement.TryGetSpawn(scene, out Vector3 spawn, out Vector3 forward, out string error) || !TryLoadMaterials(MaterialNames, out Material[] materials, out error))
                {
                    result.Error = error;
                    return result;
                }

                panel = Build(scene, managed, spawn, forward, materials, panelFont).transform;
                result.Created = true;
                result.Changes.Add($"全車両リセットのパネルを置いた: {YakimaTankScenePlacement.RootName}/{PanelName}");
            }

            YakimaTankResetController controller = YakimaTankSceneRegistry.FindResetControllers(scene).FirstOrDefault();
            if (controller == null)
            {
                result.Error = "全車両リセットのパネルに受付がありません。変えずに止めました。";
                return result;
            }

            YakimaTankVehicleRegistry registry = registries[0];
            if (controller.registry != registry)
            {
                Undo.RecordObject(controller, "YakimaTank の全車両リセットのパネル");
                controller.registry = registry;
                UdonSharpEditorUtility.CopyProxyToUdon(controller);
                EditorUtility.SetDirty(controller);
                EditorUtility.SetDirty(UdonSharpEditorUtility.GetBackingUdonBehaviour(controller));
                EditorSceneManager.MarkSceneDirty(scene);
                result.Changes.Add("全車両リセットの受付に、シーンの車両の一覧を入れた");
            }

            if (Relabel(controller))
            {
                result.Changes.Add("共通操作欄の表示を日本語にした");
            }

            if (ApplyFont(panel, panelFont, onlyDefault: font == null))
            {
                result.Changes.Add("パネルの文字のフォントを変えた: " + panelFont.name);
            }

            result.Panel = panel.gameObject;
            result.Controller = controller;
            result.Problems.AddRange(YakimaTankSceneRegistry.Check(scene));
            if (result.Problems.Count > 0)
            {
                result.Error = "シーンの車両の一覧・参照・開始姿勢か全車両リセットの受付に、合わない所があります。" + YakimaTankScenePlacement.LeftoverNote + ": " + string.Join(" / ", result.Problems);
                return result;
            }

            result.Succeeded = true;
            return result;
        }

        /// <summary>
        /// 英字で置いた前のパネルの文字を日本語にする。状態の文字は実行中に作り直すので、保存するのは始まる前の文字。
        /// </summary>
        private static bool Relabel(YakimaTankResetController controller)
        {
            Text label = controller.transform.Find(LabelName)?.GetComponentInChildren<Text>(true);
            bool changed = label != null && label.text == OldButtonLabel && SetText(label, ButtonLabel);
            return controller.statusText != null && SetText(controller.statusText, InitialStatus()) || changed;
        }

        private static bool SetText(Text target, string value)
        {
            if (target.text == value)
            {
                return false;
            }

            Undo.RecordObject(target, "YakimaTank のパネルの文字");
            target.text = value;
            EditorUtility.SetDirty(target);
            EditorSceneManager.MarkSceneDirty(target.gameObject.scene);
            return true;
        }

        internal static Font LoadPanelFont()
        {
            string path = AssetDatabase.GUIDToAssetPath(PanelFontGuid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Font>(path);
        }

        internal static bool ApplyFont(Transform panel, Font font, bool onlyDefault)
        {
            Font legacyFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            bool changed = false;
            foreach (Text text in panel.GetComponentsInChildren<Text>(true))
            {
                if (text.font == font || (onlyDefault && text.font != null && text.font != legacyFont))
                {
                    continue;
                }

                Undo.RecordObject(text, "YakimaTank のパネルのフォント");
                text.font = font;
                EditorUtility.SetDirty(text);
                changed = true;
            }

            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(panel.gameObject.scene);
            }

            return changed;
        }

        private static string InitialStatus()
        {
            return YakimaTankResetController.StatusText(YakimaTankResetController.StatusSyncing, 0, 0, false);
        }

        /// <summary>
        /// パネルを作る。前（-Z の面）を Spawn へ向け、床（Spawn の高さ）から立てる。上に共通操作欄（ボタンと状態の文字）、
        /// 間を空けて下に #6 の車両ごとの行の場所。受付はボタンの面に置き、Interact の当たり判定はボタンの面だけにする。
        /// </summary>
        private static GameObject Build(Scene scene, Transform managed, Vector3 spawn, Vector3 forward, Material[] materials, Font font)
        {
            GameObject panel = YakimaTankSetupService.CreateInScene(scene, PanelName);
            Undo.RegisterCreatedObjectUndo(panel, "YakimaTank の全車両リセットのパネル");
            panel.transform.SetParent(managed, false);
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            panel.transform.SetPositionAndRotation(spawn + right * SpawnSideOffset, Quaternion.LookRotation(right, Vector3.up));

            Box(panel.transform, "Board", new Vector3(0f, 1.3f, 0.03f), new Vector3(1.6f, 1.2f, 0.02f), materials[0]);
            Transform common = Child(panel.transform, CommonName, new Vector3(0f, 1.6f, 0f));
            Child(panel.transform, VehicleRowsName, VehicleRowsPosition);

            Transform button = Child(common, ButtonName, new Vector3(0f, 0.15f, -0.03f));
            button.gameObject.AddComponent<BoxCollider>().size = ButtonSize;
            GameObject readyFace = Box(button, "ReadyFace", Vector3.zero, ButtonSize, materials[1]).gameObject;
            GameObject busyFace = Box(button, "BusyFace", Vector3.zero, ButtonSize, materials[2]).gameObject;
            readyFace.SetActive(false);
            Label(button, LabelName, new Vector3(0f, 0f, -ButtonSize.z * 0.5f - 0.005f), new Vector2(1.0f, 0.2f), 90, TextAnchor.MiddleCenter, ButtonLabel, font);
            Text status = Label(common, StatusName, new Vector3(0f, -0.17f, -0.01f), new Vector2(1.5f, 0.35f), 44, TextAnchor.UpperCenter, InitialStatus(), font);

            var controller = UdonSharpUndo.AddComponent<YakimaTankResetController>(button.gameObject);
            controller.statusText = status;
            controller.readyFace = readyFace;
            controller.busyFace = busyFace;
            UdonSharpEditorUtility.CopyProxyToUdon(controller);
            UdonBehaviour udon = UdonSharpEditorUtility.GetBackingUdonBehaviour(controller);
            udon.InteractionText = InteractText;
            if (YakimaTankSetupService.TryGetSyncType(typeof(YakimaTankResetController), out Networking.SyncType sync))
            {
                udon.SyncMethod = sync;
            }

            EditorSceneManager.MarkSceneDirty(scene);
            return panel;
        }

        /// <summary>デバッグ UI と同じ色の材質を、names の順に読む。パッケージの Prefab の隣にある。</summary>
        internal static bool TryLoadMaterials(string[] names, out Material[] materials, out string error)
        {
            materials = null;
            error = null;
            string prefab = YakimaTankDebugPanelPlacement.PrefabPath;
            string folder = prefab == null ? null : Path.GetDirectoryName(prefab)?.Replace('\\', '/');
            materials = names.Select(n => folder == null ? null : AssetDatabase.LoadAssetAtPath<Material>($"{folder}/YakimaTankDebugPanel_{n}.mat")).ToArray();
            if (materials.Any(m => m == null))
            {
                error = "パネルの材質がありません（デバッグ UI の材質を使います）: " + folder;
                return false;
            }

            return true;
        }

        private static Transform Child(Transform parent, string name, Vector3 position)
        {
            var created = new GameObject(name);
            created.transform.SetParent(parent, false);
            created.transform.localPosition = position;
            return created.transform;
        }

        /// <summary>当たり判定のない箱。CreatePrimitive は BoxCollider を付けるので外す（押すのはボタンの当たり判定だけ）。</summary>
        internal static Transform Box(Transform parent, string name, Vector3 position, Vector3 scale, Material material)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            SceneManager.MoveGameObjectToScene(cube, parent.gameObject.scene);
            cube.name = name;
            Object.DestroyImmediate(cube.GetComponent<Collider>());
            cube.transform.SetParent(parent, false);
            cube.transform.localPosition = position;
            cube.transform.localScale = scale;
            cube.GetComponent<MeshRenderer>().sharedMaterial = material;
            return cube.transform;
        }

        /// <summary>
        /// ワールド空間の Canvas の Text（Udon が書き換えられる文字。TextMesh の文字は Udon に公開されていない）。
        /// 操作はしないので、UI の入力の部品と当たり判定は付けない（Interact を邪魔しない）。
        /// </summary>
        internal static Text Label(Transform parent, string name, Vector3 position, Vector2 size, int fontSize, TextAnchor anchor, string text, Font font)
        {
            var canvasObject = new GameObject(name, typeof(RectTransform));
            SceneManager.MoveGameObjectToScene(canvasObject, parent.gameObject.scene);
            var canvasRect = (RectTransform)canvasObject.transform;
            canvasRect.SetParent(parent, false);
            canvasObject.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            canvasRect.localPosition = position;
            canvasRect.localScale = Vector3.one * CanvasScale;
            canvasRect.sizeDelta = size / CanvasScale;

            var textObject = new GameObject("Text", typeof(RectTransform));
            var textRect = (RectTransform)textObject.transform;
            textRect.SetParent(canvasRect, false);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;
            Text label = textObject.AddComponent<Text>();
            label.font = font != null ? font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = fontSize;
            label.alignment = anchor;
            label.color = Color.white;
            label.supportRichText = true;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;
            label.text = text;
            return label;
        }
    }
}
