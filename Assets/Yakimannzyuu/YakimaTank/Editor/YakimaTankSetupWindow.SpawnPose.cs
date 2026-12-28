using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 手順 8 の、シーンの車両の一覧と車両ごとの開始姿勢。判定・記録・ビルドの前の確かめは YakimaTankSceneRegistry に任せる。
    /// 開始姿勢の数値の欄は置かない。開始姿勢は車体の位置から決まり、数値だけを変えると車体とずれてビルドが止まるため。
    /// </summary>
    public sealed partial class YakimaTankSetupWindow
    {
        // Layout のときのシーンの状態。描画の途中で行の数が変わらないよう、描くときはこれだけを見る。
        private IReadOnlyList<YakimaTankSpawnPoseStatus> _spawnPoses = new YakimaTankSpawnPoseStatus[0];
        private IReadOnlyList<string> _sceneProblems = new string[0];
        private bool _containerMoved;

        /// <summary>今見せている、車両ごとの開始姿勢。手順 8 のほかでは空。</summary>
        internal IReadOnlyList<YakimaTankSpawnPoseStatus> ShownSpawnPoses => _spawnPoses;

        /// <summary>「動かした位置を設定に入れる」を出しているか。</summary>
        internal bool ContainerMoved => _containerMoved;

        private void UpdateSceneState()
        {
            if (step != YakimaTankSetupStep.Output)
            {
                _spawnPoses = new YakimaTankSpawnPoseStatus[0];
                return;
            }

            Scene scene = EditorSceneManager.GetActiveScene();
            _spawnPoses = YakimaTankSceneRegistry.SpawnPoses(scene);
            _sceneProblems = YakimaTankSceneRegistry.Check(scene);
            Transform container = FindContainer(scene);
            _containerMoved = container != null && YakimaTankScenePlacement.IsContainerMoved(settings, container);
        }

        /// <summary>車両を置いた・消した・シーンを替えたとき。実行中は何度も起きるので描き直さない。</summary>
        private void RepaintForScene()
        {
            targets.MarkStale();
            if (!EditorApplication.isPlaying)
            {
                Repaint();
            }
        }

        /// <summary>見せている車両が、調べた後に動いたか、消えたか、別の車体を指すようになったか、開始姿勢の記録が変わったか。シーンを探し直さず、控えた車両だけを見る。</summary>
        internal bool HasShownVehicleMoved()
        {
            return !EditorApplication.isPlaying && _spawnPoses.Any(HasMoved);
        }

        private static bool HasMoved(YakimaTankSpawnPoseStatus status)
        {
            if (status.Sync == null || status.Sync.vehicle != status.Vehicle)
            {
                return true;
            }

            YakimaTankVehicle vehicle = status.Vehicle;
            if (status.State == YakimaTankSpawnPoseState.WrongBody || vehicle == null || vehicle.body == null)
            {
                return false;
            }

            Transform body = vehicle.body.transform;
            return body.position != status.Position || body.rotation != status.Rotation ||
                   !status.Recorded.Equals((vehicle.hasSpawnPose, vehicle.spawnPosition, vehicle.spawnRotation));
        }

        private void DrawRegistry()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("シーンの車両の一覧と開始姿勢", EditorStyles.boldLabel);
            DrawSceneProblems();
            if (_spawnPoses.Count > 0)
            {
                EditorGUILayout.LabelField("開始の位置を変えるには、「選ぶ」で選んだ物を Scene で動かし、「シーンの車両一覧を更新」で今の位置と向きを記録します。" +
                                           "ほかの車両やパネルと重ならないことも確かめてください。", EditorStyles.wordWrappedMiniLabel);
            }

            for (int index = 0; index < _spawnPoses.Count; index++)
            {
                DrawSpawnPose(index, _spawnPoses[index]);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("シーンの車両一覧を更新", "一覧を作り直し、すべての車両の今の位置と向きを開始姿勢として記録して、確かめ直します。")))
                {
                    UpdateRegistry();
                }

                using (new EditorGUI.DisabledScope(!EditorSceneManager.GetActiveScene().isDirty))
                {
                    if (GUILayout.Button(new GUIContent("シーンを保存", "今のシーンを保存します。このシーンのほかの未保存の変更も一緒に保存します。")))
                    {
                        SaveScene();
                    }
                }
            }
        }

        private void DrawSceneProblems()
        {
            int poses = _spawnPoses.Count(status => status.Problem != null);
            string[] others = _sceneProblems.Except(_spawnPoses.Select(status => status.Problem)).ToArray();
            if (poses == 0 && others.Length == 0)
            {
                EditorGUILayout.HelpBox($"一覧と開始姿勢は合っています（車両 {_spawnPoses.Count} 台）。", MessageType.None);
                return;
            }

            string text = "シーンに、実際の車両と合わない所があります。「生成」はできますが、VRChat SDK のビルドは止まります。";
            if (poses > 0)
            {
                text += $"\n開始姿勢が合わない車両：{poses} 台（下の一覧）。このままでは、復活で開始の位置に戻れないことがあります。";
            }

            if (others.Length > 0)
            {
                text += "\nこのままでは、車両同士の当たり・同期・管理パネル（全車両リセット・Bot の行）などが正しく動かないことがあります。\n" + string.Join("\n", others);
            }

            EditorGUILayout.HelpBox(text, MessageType.Warning);
        }

        private static void DrawSpawnPose(int index, YakimaTankSpawnPoseStatus status)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox($"{index + 1}. {SpawnPoseText(status)}", status.Problem == null ? MessageType.None : MessageType.Warning);
                using (new EditorGUI.DisabledScope(status.Sync == null))
                {
                    if (GUILayout.Button(new GUIContent("選ぶ", "この車両を動かすときに選ぶ物（配置で置いた車両は入れ物）を、Hierarchy で選びます。"), GUILayout.Width(50f)))
                    {
                        Selection.activeGameObject = MoveTarget(status);
                        EditorGUIUtility.PingObject(Selection.activeGameObject);
                    }
                }
            }
        }

        internal static string SpawnPoseText(YakimaTankSpawnPoseStatus status)
        {
            if (status.Sync == null)
            {
                return status.Path + "：消えた車両";
            }

            string now = "\n今：" + PoseText(status.Position, status.Rotation);
            switch (status.State)
            {
                case YakimaTankSpawnPoseState.WrongBody:
                    return status.Path + "：同期が自分の車体を指していません。一覧の更新では直りません。" +
                           "先に Inspector で YakimaTankVehicleSync の vehicle を直してください（Prefab の値に戻すと直ります）。";
                case YakimaTankSpawnPoseState.Missing:
                    return status.Path + "：開始姿勢の記録がありません" + now;
                case YakimaTankSpawnPoseState.Moved:
                    return status.Path + "：今の位置か向きが、記録した開始姿勢と違います\n開始：" + RecordedText(status) + now;
                default:
                    return status.Path + "：記録済み\n開始：" + RecordedText(status);
            }
        }

        private static string RecordedText(YakimaTankSpawnPoseStatus status)
        {
            return PoseText(status.Recorded.Position, status.Recorded.Rotation);
        }

        private static string PoseText(Vector3 position, Quaternion rotation)
        {
            return $"位置 {position.ToString("F2")}・向き {rotation.eulerAngles.ToString("F1")}";
        }

        /// <summary>
        /// 車両を動かすときに選ぶ物。配置で置いた車両は入れ物を選ぶ。入れ物の中で車両だけを動かすと、次の配置・更新が手の変更として止まるため。
        /// 同期の参照が違う車両は、直す部品のある車両そのものを選ぶ。
        /// </summary>
        internal static GameObject MoveTarget(YakimaTankSpawnPoseStatus status)
        {
            Transform parent = status.Sync.transform.parent;
            bool placed = parent != null && parent.name.StartsWith(YakimaTankScenePlacement.PlacementPrefix, StringComparison.Ordinal);
            return placed && status.State != YakimaTankSpawnPoseState.WrongBody ? parent.gameObject : status.Sync.gameObject;
        }

        /// <summary>「シーンの車両一覧を更新」のボタンの処理。更新では直らない問題が残れば、直ったように見せない。</summary>
        internal void UpdateRegistry()
        {
            Scene scene = EditorSceneManager.GetActiveScene();
            List<string> changes = YakimaTankSceneRegistry.Update(scene);
            List<string> problems = YakimaTankSceneRegistry.Check(scene);
            _messages.Clear();
            _messages.Add("一覧の更新：" + (changes.Count > 0 ? string.Join(" / ", changes) : "変えた所はありません。"));
            _messages.Add(problems.Count == 0
                ? $"再検査：一覧と開始姿勢は合っています（車両 {YakimaTankSceneRegistry.FindVehicles(scene).Count} 台）。" +
                  (scene.isDirty ? "シーンを保存してください。" : string.Empty)
                : $"Error 再検査：まだ合わない所が {problems.Count} 件あります。VRChat SDK のビルドは止まります。\n{string.Join("\n", problems)}");
            Repaint();
        }

        /// <summary>「シーンを保存」のボタンの処理。</summary>
        internal void SaveScene()
        {
            Scene scene = EditorSceneManager.GetActiveScene();
            bool saved = EditorSceneManager.SaveScene(scene);
            _messages.Clear();
            _messages.Add(saved
                ? "シーンを保存しました：" + EditorSceneManager.GetActiveScene().path
                : $"Error シーン「{SceneName(scene)}」を保存しませんでした。");
        }

        /// <summary>配置の入れ物を動かした後の案内。設定の配置の位置も合わせないと、次の配置・更新が競合で止まる。</summary>
        private void DrawMovedContainer()
        {
            if (!_containerMoved)
            {
                return;
            }

            EditorGUILayout.HelpBox("配置の入れ物の位置か向きが、設定の配置の位置と違います。このままでは「今のシーンに配置・更新」が競合で止まります。" +
                                    "動かした位置を使うなら設定に入れ、うっかり動かしたなら入れ物を元に戻してください。", MessageType.Warning);
            if (GUILayout.Button(new GUIContent("動かした位置を設定に入れる", "入れ物の今の位置と向きを、この設定の配置の位置にします。シーンと配置 ID は変えません。Undo で戻せます。")))
            {
                AdoptContainerPose();
            }
        }

        /// <summary>「動かした位置を設定に入れる」のボタンの処理。</summary>
        internal void AdoptContainerPose()
        {
            Transform container = FindContainer(EditorSceneManager.GetActiveScene());
            string error = container == null ? "配置の入れ物がありません。" : YakimaTankScenePlacement.AdoptContainerPose(settings, container);
            _messages.Clear();
            _messages.Add(error != null
                ? "Error 配置の位置：" + error
                : $"配置の位置：入れ物の今の位置 {settings.placementPosition.ToString("F2")} と向きを設定に入れました。" +
                  (EditorUtility.IsDirty(settings) ? "設定にほかの未保存の変更があるので、設定ファイルはまだ保存していません。" : string.Empty));
            Repaint();
        }
    }
}
