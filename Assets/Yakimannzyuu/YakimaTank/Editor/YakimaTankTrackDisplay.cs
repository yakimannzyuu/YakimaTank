using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 履帯の表示（基本演出 SPEC「履帯クリップのスクラブ方式」・FX-TRK-01・FX-OPT-01、#14 T7）。
    /// 設定の左右のクリップを、生成車両のルートからのバインドで、生成した車両の中の Renderer に解く。
    /// 使える側のクリップを、出力 Prefab ごとの表示用 Controller（左右 2 レイヤーに 1 状態ずつ）の、その側の状態に結線する。
    /// </summary>
    internal static class YakimaTankTrackDisplay
    {
        public const string LeftLayerName = "Left";
        public const string RightLayerName = "Right";
        public const string StateName = "Track";
        public const int LeftLayer = 0;
        public const int RightLayer = 1;

        /// <summary>演出の Udon に渡す、クリップを使えない側のレイヤーの番号。</summary>
        public const int UnusedLayer = -1;

        /// <summary>出力 Prefab の名前の後ろに付けて、同じフォルダに置く Controller の名前。</summary>
        public const string ControllerSuffix = "_YakimaTankTracks.controller";

        private const string ShapePrefix = "blendShape.";

        /// <summary>1 つの側のクリップを解いた結果。</summary>
        internal sealed class Side
        {
            /// <summary>設定のクリップ。空なら null（その側は休ませ、理由も出さない）。</summary>
            public AnimationClip Clip;

            /// <summary>クリップのバインドが解けた先（生成した車両の中）。</summary>
            public SkinnedMeshRenderer Renderer;

            public EditorCurveBinding[] Bindings = new EditorCurveBinding[0];

            /// <summary>クリップがあるのに使えない理由。使えれば null。</summary>
            public string Problem;

            public bool Usable => Clip != null && Problem == null;
        }

        public static string ControllerPath(string outputPrefabPath)
        {
            string folder = Path.GetDirectoryName(outputPrefabPath)?.Replace('\\', '/');
            string name = Path.GetFileNameWithoutExtension(outputPrefabPath) + ControllerSuffix;
            return string.IsNullOrEmpty(folder) ? name : folder + "/" + name;
        }

        /// <summary>
        /// 1 つの側のクリップを解く。バインドは生成車両のルートからのパス（`Model/…`、元のモデルのルート自身は `Model`）で、
        /// SkinnedMeshRenderer のシェイプキーだけを、1 つの Renderer の上で動かすこと。設定の対象があれば、解けた Renderer がそれと同じであること。
        /// target は、設定の対象を生成した車両の中へ写したもの（設定が空なら null）。targetUnmapped は、設定の対象を写せなかったとき。
        /// </summary>
        public static Side Resolve(AnimationClip clip, SkinnedMeshRenderer target, bool targetUnmapped, Transform root, Transform model)
        {
            return Resolve(clip, target, targetUnmapped, path => FindUnique(root, path), model);
        }

        /// <summary>
        /// 生成の前に、左右のクリップが使えるかを元のモデルのまま調べる。使えない側だけを、生成と同じ文の Warning にする。
        /// 生成と同じ解決を使い、生成車両の `Model` に当たる所だけを元のモデルのルートに読み替える（検証のたびに車両を組み立てないため）。
        /// そのため `Model` の外を動かすクリップだけは、外の部位を見分けられず「パスを 1 つに決められない」の文になる。
        /// </summary>
        internal static List<SetupDiagnostic> Diagnose(YakimaTankSetupSettingsV0_8 settings)
        {
            var diagnostics = new List<SetupDiagnostic>();
            if (settings == null || settings.modelPrefab == null)
            {
                return diagnostics;
            }

            (Side left, Side right) = ResolveInModel(settings);
            foreach ((string field, string targetField, string name, Side side) in new[]
                     {
                         (nameof(settings.leftTrackClip), nameof(settings.leftTrackTarget), "左", left),
                         (nameof(settings.rightTrackClip), nameof(settings.rightTrackTarget), "右", right)
                     })
            {
                if (side.Clip != null && !side.Usable)
                {
                    diagnostics.Add(new SetupDiagnostic
                    {
                        Severity = SetupSeverity.Warning,
                        Field = field,
                        Message = $"{name}の履帯のクリップを使えないので、{name}の履帯は動かしません。{side.Problem}",
                        Places = new[] { YakimaTankDiagnosticPlace.Of(field), YakimaTankDiagnosticPlace.Of(targetField) }
                    });
                }
            }

            return diagnostics;
        }

        /// <summary>左右のクリップを、元のモデルのまま解いた結果。画面の線と <see cref="Diagnose"/> が同じ結果を使う。</summary>
        internal static (Side Left, Side Right) ResolveInModel(YakimaTankSetupSettingsV0_8 settings)
        {
            Transform model = settings.modelPrefab.transform;
            Side ResolveSide(AnimationClip clip, SkinnedMeshRenderer target) =>
                Resolve(clip, target, target != null && target.transform.root != model, path => FindInModel(model, path), model);

            Side left = ResolveSide(settings.leftTrackClip, settings.leftTrackTarget);
            Side right = ResolveSide(settings.rightTrackClip, settings.rightTrackTarget);
            RejectShared(left, right);
            return (left, right);
        }

        /// <summary>生成車両のルートからのパス（`Model`・`Model/…`）を、元のモデルの中で解く。1 つに決まらないか、モデルの外なら null。</summary>
        private static Transform FindInModel(Transform model, string path)
        {
            const string prefix = YakimaTankSetupService.ModelName + "/";
            return path == YakimaTankSetupService.ModelName ? model
                : path.StartsWith(prefix, StringComparison.Ordinal) ? FindUnique(model, path.Substring(prefix.Length))
                : null;
        }

        private static Side Resolve(AnimationClip clip, SkinnedMeshRenderer target, bool targetUnmapped, Func<string, Transform> find, Transform model)
        {
            var side = new Side { Clip = clip };
            if (clip == null)
            {
                return side;
            }

            side.Problem = FindProblem(side, clip, target, targetUnmapped, find, model);
            return side;
        }

        private static string FindProblem(Side side, AnimationClip clip, SkinnedMeshRenderer target, bool targetUnmapped, Func<string, Transform> find, Transform model)
        {
            if (targetUnmapped)
            {
                return "設定の対象が、生成したモデルの中に見つかりません。";
            }

            if (AnimationUtility.GetObjectReferenceCurveBindings(clip).Length > 0)
            {
                return "参照を入れ替えるカーブがあります。動かせるのは SkinnedMeshRenderer のシェイプキーだけです。";
            }

            // 位相を飛ばして入れるので、イベントが呼ばれる時機が決まらない。
            if (AnimationUtility.GetAnimationEvents(clip).Length > 0)
            {
                return "アニメーションのイベントがあります。";
            }

            EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
            if (bindings.Length == 0)
            {
                return "動かす値がありません。";
            }

            var renderers = new HashSet<SkinnedMeshRenderer>();
            foreach (EditorCurveBinding binding in bindings)
            {
                string at = $"（{binding.path} の {binding.type?.Name}.{binding.propertyName}）";
                if (binding.type != typeof(SkinnedMeshRenderer) || !binding.propertyName.StartsWith(ShapePrefix, StringComparison.Ordinal))
                {
                    return "SkinnedMeshRenderer のシェイプキー以外を動かします" + at;
                }

                Transform found = find(binding.path);
                if (found == null)
                {
                    return "パスを、生成した車両の中で 1 つに決められません" + at;
                }

                if (!found.IsChildOf(model))
                {
                    return $"元のモデル（{YakimaTankSetupService.ModelName}）の外を動かします" + at;
                }

                var renderer = found.GetComponent<SkinnedMeshRenderer>();
                if (renderer == null)
                {
                    return "パスの先に SkinnedMeshRenderer がありません" + at;
                }

                string shape = binding.propertyName.Substring(ShapePrefix.Length);
                if (renderer.sharedMesh == null || renderer.sharedMesh.GetBlendShapeIndex(shape) < 0)
                {
                    return "Renderer のメッシュにそのシェイプキーがありません" + at;
                }

                renderers.Add(renderer);
            }

            if (renderers.Count != 1)
            {
                return "2 つ以上の Renderer を動かします。1 つの側のクリップが動かせるのは 1 つの Renderer だけです。";
            }

            SkinnedMeshRenderer resolved = renderers.First();
            if (target != null && target != resolved)
            {
                return $"設定の対象（{target.name}）と違う Renderer（{resolved.name}）を動かします。";
            }

            side.Renderer = resolved;
            side.Bindings = bindings;
            return null;
        }

        /// <summary>
        /// アニメーションのパスを、ルートから 1 段ずつたどる。どの段でも、その名前の子がちょうど 1 つでなければ解けない（null）。
        /// Unity は同じ名前の兄弟の最初の 1 つに結ぶので、左右で同じ名前の階層などでは、狙った側と違う Renderer を動かしうるため。
        /// </summary>
        public static Transform FindUnique(Transform root, string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return root;
            }

            Transform current = root;
            foreach (string name in path.Split('/'))
            {
                Transform next = null;
                int count = 0;
                foreach (Transform child in current)
                {
                    if (child.name == name)
                    {
                        next = child;
                        count++;
                    }
                }

                if (count != 1)
                {
                    return null;
                }

                current = next;
            }

            return current;
        }

        /// <summary>
        /// 左右のクリップが同じ値（パス・型・プロパティ）を動かすなら、どちらの側も使わない。
        /// 後のレイヤー（右）が上書きして左が出ないうえ、どちらを正とするかを決められないため。
        /// </summary>
        public static void RejectShared(Side left, Side right)
        {
            if (!left.Usable || !right.Usable)
            {
                return;
            }

            var leftKeys = new HashSet<(string, Type, string)>(left.Bindings.Select(b => (b.path, b.type, b.propertyName)));
            EditorCurveBinding[] shared = right.Bindings.Where(b => leftKeys.Contains((b.path, b.type, b.propertyName))).ToArray();
            if (shared.Length == 0)
            {
                return;
            }

            string problem = $"左右のクリップが同じ値を動かします（{shared[0].path} の {shared[0].propertyName}）。";
            left.Problem = problem;
            right.Problem = problem;
        }

        /// <summary>
        /// 置き場所の Controller を、この出力 Prefab の生成が書いてよいか。まだ何もないか、前の生成が置いた（出力 Prefab のルートの Animator が指す）ときだけ書く。
        /// 元のモデルの Animator が使う Controller は、出力 Prefab から指されていても書かない（元のモデルの Controller を保護する）。書けなければ理由を返す。
        /// </summary>
        public static string ClaimProblem(string controllerPath, GameObject existingOutput, GameObject model)
        {
            Object existing = AssetDatabase.LoadMainAssetAtPath(controllerPath);
            if (existing == null)
            {
                return File.Exists(Path.GetFullPath(controllerPath)) || Directory.Exists(Path.GetFullPath(controllerPath))
                    ? "履帯の表示用の Controller の置き場所に、Unity が読めないファイルがあります。上書きしないので、動かすか消してください: " + controllerPath
                    : null;
            }

            if (model != null && model.GetComponentsInChildren<Animator>(true).Any(animator => animator.runtimeAnimatorController == existing))
            {
                return "履帯の表示用の Controller の置き場所にあるのは、元のモデルの Controller です。上書きしないので、出力先を変えてください: " + controllerPath;
            }

            Animator owner = existingOutput == null ? null : existingOutput.GetComponent<Animator>();
            if (!(existing is AnimatorController controller) || owner == null || owner.runtimeAnimatorController != existing)
            {
                return "履帯の表示用の Controller の置き場所に、この出力 Prefab が使っていないアセットがあります。上書きしないので、動かすか消してください: " + controllerPath;
            }

            // 出力 Prefab が指していても、生成が作る形から外れていれば手で編集したものとみなし、上書きしない（作り直しで手の編集を消さない）。
            string edited = UnmanagedEdit(controller);
            if (edited != null)
            {
                return $"履帯の表示用の Controller が、生成で作る形から変わっています（{edited}）。手で編集した内容を消さないので上書きしません。" +
                       "残すなら別の名前に変えるか移してから、生成し直してください: " + controllerPath;
            }

            return null;
        }

        /// <summary>
        /// 生成が作る形（<see cref="Write"/> の結果）と今の Controller の違い。同じなら null。
        /// 生成が毎回書き直す値（各側の状態のクリップ）以外の、レイヤー・パラメーター・状態機械・状態・遷移・
        /// 振る舞い・ブレンドツリーなどが変わっていれば、管理外の編集として最初の違いを返す。
        /// </summary>
        internal static string UnmanagedEdit(AnimatorController controller)
        {
            if (controller.parameters.Length != 0)
            {
                return "パラメーターがある";
            }

            if (!HasTrackLayers(controller))
            {
                return "レイヤー・状態機械・状態の並びが違う";
            }

            AnimatorControllerLayer[] layers = controller.layers;
            for (int index = 0; index < layers.Length; index++)
            {
                AnimatorControllerLayer layer = layers[index];
                // 先頭のレイヤーのウェイトは Unity が使わないので比べない。
                if ((index != LeftLayer && !Mathf.Approximately(layer.defaultWeight, 1f)) ||
                    layer.blendingMode != AnimatorLayerBlendingMode.Override || layer.avatarMask != null ||
                    layer.iKPass || layer.syncedLayerAffectsTiming)
                {
                    return $"レイヤー {layer.name} の設定";
                }

                AnimatorStateMachine machine = layer.stateMachine;
                AnimatorState state = machine.states[0].state;
                if (machine.defaultState != state || state.speed != 0f || state.speedParameterActive ||
                    state.timeParameterActive || state.cycleOffset != 0f || state.cycleOffsetParameterActive ||
                    state.mirror || state.mirrorParameterActive || state.iKOnFeet || state.writeDefaultValues ||
                    !string.IsNullOrEmpty(state.tag) || (state.motion != null && !(state.motion is AnimationClip)))
                {
                    return $"レイヤー {layer.name} の状態の設定";
                }
            }

            string path = AssetDatabase.GetAssetPath(controller);
            if (!string.IsNullOrEmpty(path))
            {
                Object extra = AssetDatabase.LoadAllAssetsAtPath(path).FirstOrDefault(asset =>
                    asset != null && !(asset is AnimatorController) && !(asset is AnimatorStateMachine) &&
                    !(asset is AnimatorState));
                if (extra != null)
                {
                    return $"生成が作らないオブジェクト（{extra.GetType().Name} {extra.name}）がある";
                }
            }

            return null;
        }

        /// <summary>
        /// 表示用の Controller を作るか、前の生成が作ったものをその場で直して保存する（GUID と中のオブジェクトを保つ）。
        /// 左右 2 レイヤー（状態機械もレイヤーと同じ名前）に、状態を 1 つずつ置く。レイヤーウェイト 1、遷移なし、状態速度 0、Write Defaults オフ。
        /// left・right はその側の状態に結ぶクリップで、使えない側は null（状態にクリップを持たせず、誤って動かさない）。
        /// 作り直すのは今回新しく作った Controller だけ。既存の Controller が生成の形から外れていれば（手で編集したなど）、
        /// レイヤーやパラメーターを消さずに例外を出す（<see cref="ClaimProblem"/> の判定と同じ）。保存できなければ例外を出す。
        /// </summary>
        public static AnimatorController Write(string path, AnimationClip left, AnimationClip right, out bool created)
        {
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            created = controller == null;
            if (created)
            {
                controller = AnimatorController.CreateAnimatorControllerAtPath(path);
                if (controller == null)
                {
                    throw new InvalidOperationException("履帯の表示用の Controller を作れませんでした: " + path);
                }

                Rebuild(controller);
            }
            else
            {
                string edited = UnmanagedEdit(controller);
                if (edited != null)
                {
                    throw new InvalidOperationException(
                        $"履帯の表示用の Controller が、生成で作る形から変わっています（{edited}）。手で編集した内容を消さないので上書きしません: " + path);
                }
            }

            SetTrack(controller, LeftLayer, left);
            SetTrack(controller, RightLayer, right);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            if (EditorUtility.IsDirty(controller))
            {
                throw new InvalidOperationException("履帯の表示用の Controller を保存できませんでした: " + path);
            }

            return controller;
        }

        /// <summary>
        /// その側の状態の、完全な名前（状態機械の名前と状態の名前）のハッシュ。文字列を直書きせず、作った状態機械と状態の名前から求める。
        /// T1 の初回の実行で、レイヤーの名前だけを変えて状態機械の名前が違うと、Play が警告だけを出して何もしなかったため。
        /// </summary>
        public static int StateHash(AnimatorController controller, int layer)
        {
            AnimatorStateMachine machine = controller.layers[layer].stateMachine;
            return Animator.StringToHash(machine.name + "." + machine.states[0].state.name);
        }

        /// <summary>その側の状態（Controller の形が <see cref="HasTrackLayers"/> を満たすこと）。</summary>
        public static AnimatorState State(AnimatorController controller, int layer)
        {
            return controller.layers[layer].stateMachine.states[0].state;
        }

        public static bool HasTrackLayers(AnimatorController controller)
        {
            AnimatorControllerLayer[] layers = controller.layers;
            return controller.parameters.Length == 0 && layers.Length == 2 &&
                   IsTrackLayer(layers[LeftLayer], LeftLayerName) && IsTrackLayer(layers[RightLayer], RightLayerName);
        }

        private static bool IsTrackLayer(AnimatorControllerLayer layer, string name)
        {
            AnimatorStateMachine machine = layer.stateMachine;
            if (layer.name != name || layer.syncedLayerIndex >= 0 || machine == null || machine.name != name ||
                machine.stateMachines.Length != 0 || machine.anyStateTransitions.Length != 0 || machine.entryTransitions.Length != 0 ||
                machine.behaviours.Length != 0 || machine.states.Length != 1)
            {
                return false;
            }

            AnimatorState state = machine.states[0].state;
            return state != null && state.name == StateName && state.transitions.Length == 0 && state.behaviours.Length == 0;
        }

        private static void Rebuild(AnimatorController controller)
        {
            for (int index = controller.layers.Length - 1; index >= 0; index--)
            {
                controller.RemoveLayer(index);
            }

            foreach (AnimatorControllerParameter parameter in controller.parameters)
            {
                controller.RemoveParameter(parameter);
            }

            foreach (string name in new[] { LeftLayerName, RightLayerName })
            {
                controller.AddLayer(name);
                AnimatorStateMachine machine = controller.layers[controller.layers.Length - 1].stateMachine;

                // AddLayer も状態機械にレイヤーの名前を付けるが、完全な状態名は状態機械の名前で決まるので、ここで明示する。
                machine.name = name;
                machine.AddState(StateName);
                EditorUtility.SetDirty(machine);
            }
        }

        private static void SetTrack(AnimatorController controller, int index, AnimationClip clip)
        {
            AnimatorControllerLayer[] layers = controller.layers;
            AnimatorControllerLayer layer = layers[index];
            layer.defaultWeight = 1f;
            layer.blendingMode = AnimatorLayerBlendingMode.Override;
            layer.avatarMask = null;
            layer.iKPass = false;
            controller.layers = layers;

            AnimatorStateMachine machine = layer.stateMachine;
            AnimatorState state = machine.states[0].state;
            state.motion = clip;
            state.speed = 0f;
            state.speedParameterActive = false;
            state.timeParameterActive = false;
            state.cycleOffset = 0f;
            state.cycleOffsetParameterActive = false;
            state.mirror = false;
            state.mirrorParameterActive = false;
            state.iKOnFeet = false;
            state.writeDefaultValues = false;
            machine.defaultState = state;
            EditorUtility.SetDirty(state);
            EditorUtility.SetDirty(machine);
        }
    }
}
