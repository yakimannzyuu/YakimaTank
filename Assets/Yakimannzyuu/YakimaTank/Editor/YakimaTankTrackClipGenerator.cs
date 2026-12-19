using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>履帯のクリップの入力の問題。画面が修正先（手順1 の対象・シェイプ・ポーズ）へ案内するのに使う。</summary>
    public enum YakimaTankTrackClipProblem
    {
        /// <summary>レシピの中の設定が、この設定でない。</summary>
        NotOwner,

        /// <summary>作る側を選んでいない。</summary>
        NoSide,

        NoModel,

        /// <summary>設定の履帯の対象が空。</summary>
        NoTarget,

        /// <summary>設定の履帯の対象が、今の元のモデルの中にない（モデルを差し替えた後など）。</summary>
        TargetOutsideModel,

        /// <summary>対象にメッシュがないか、メッシュにシェイプキーがない。</summary>
        NoShapes,

        /// <summary>対象のアニメーションのパスが 1 つに決まらない（途中に同じ名前の兄弟・名前に「/」）。</summary>
        AmbiguousPath,

        /// <summary>対象とシェイプをまだ確かめていない。</summary>
        NotConfirmed,

        ModelChanged,
        TargetChanged,
        MeshChanged,

        /// <summary>採用したシェイプがない。</summary>
        NoShapesAdopted,

        /// <summary>同じシェイプを 2 回採用した。</summary>
        DuplicateShape,

        /// <summary>採用したシェイプの名前が、今のメッシュにない。</summary>
        ShapeMissing,

        /// <summary>採用したシェイプの名前が、今のメッシュに 2 つ以上ある。</summary>
        ShapeAmbiguous,

        /// <summary>ポーズがないか、1 つだけで終端も同じ。</summary>
        TooFewPoses,

        /// <summary>ポーズの重みの数が、採用したシェイプの数と違う。</summary>
        PoseSize,

        /// <summary>重みが有限の 0〜100 でない。</summary>
        InvalidWeight,

        /// <summary>同じポーズが 2 つある（隣り合えば止まり、離れていれば戻って見える）。</summary>
        SamePoses,

        /// <summary>左右、または作る側と反対側に割り当て済みのクリップが、同じ書き込み先（パス・型・プロパティ）を持つ。</summary>
        DuplicateBinding,

        /// <summary>組み立てたクリップのカーブかイベントが、解いた結果と合わない（保存の前の突き合わせ）。</summary>
        ClipMismatch,

        /// <summary>書き込み先が、今の元のモデルを生成車両の形に置いたとき、その側の対象のシェイプに結び付かない（保存の前の突き合わせ）。</summary>
        BindingUnresolved,

        /// <summary>設定がアセットとして保存されていないので、出力先（設定の GUID のフォルダ）が決まらない。</summary>
        SettingsNotSaved,

        /// <summary>正規の出力先かレシピの置き場所に、レシピが出力として記録していないアセットがある。</summary>
        OutputOccupied,

        /// <summary>レシピがない・レシピか記録した出力が移されたなどで、正規の出力をこの設定が作ったと確かめられない。</summary>
        OwnershipUnknown,

        /// <summary>作る側の周期（m）が、有限の正の数でない（設定への適用の前の検証）。</summary>
        InvalidCycle,

        /// <summary>設定の型か設定版が、この版で変更できない（RF-01）。何も書かない。</summary>
        UnsupportedSettings
    }

    public sealed class YakimaTankTrackClipDiagnostic
    {
        /// <summary>どの側の問題か。左右の重なりは Both。</summary>
        public YakimaTankTrackSides Sides;

        public YakimaTankTrackClipProblem Problem;
        public string Message;

        public override string ToString()
        {
            return $"{Sides} {Problem}: {Message}";
        }
    }

    /// <summary>元のモデルの中の、履帯の対象の候補。</summary>
    public sealed class YakimaTankTrackTargetCandidate
    {
        public SkinnedMeshRenderer Renderer;

        /// <summary>元のモデルの中の階層パス（<see cref="YakimaTankModelPaths"/> の形。表示と照合用）。</summary>
        public string ModelPath;

        /// <summary>生成車両のルートから見たアニメーションのパス。</summary>
        public string BindingPath;

        /// <summary>メッシュの中の順のシェイプの名前。番号は並べるのにだけ使い、保存しない。</summary>
        public string[] Shapes;

        /// <summary>アニメーションのパスが 1 つに決まらない理由。決まれば null。</summary>
        public string PathProblem;
    }

    /// <summary>片側の解決の結果。キーとクリップの組み立て（E3）は、これだけを入力にする。</summary>
    public sealed class YakimaTankTrackClipPlan
    {
        public YakimaTankTrackSides Side;

        /// <summary>元のモデルの中の対象。</summary>
        public SkinnedMeshRenderer Target;

        public string BindingPath;
        public string[] Shapes;

        /// <summary>Shapes と同じ順の書き込み先。</summary>
        public EditorCurveBinding[] Bindings;

        /// <summary>前進の順のポーズ（各行は Shapes と同じ順の重み）。</summary>
        public float[][] Poses;

        /// <summary>位相 1 に置く重み。終端を指定しなければ先頭のポーズの写し。</summary>
        public float[] EndPose;
    }

    /// <summary>正しく解けた側の結果か、具体的な診断のどちらか。診断が 1 つでもあれば、どの側の結果も返さない。</summary>
    public sealed class YakimaTankTrackClipResolution
    {
        public readonly List<YakimaTankTrackClipPlan> Plans = new List<YakimaTankTrackClipPlan>();
        public readonly List<YakimaTankTrackClipDiagnostic> Diagnostics = new List<YakimaTankTrackClipDiagnostic>();

        public bool Succeeded => Diagnostics.Count == 0;

        public YakimaTankTrackClipPlan Plan(YakimaTankTrackSides side)
        {
            return Plans.FirstOrDefault(plan => plan.Side == side);
        }
    }

    /// <summary>
    /// メモリの中に組み立てた側ごとのクリップ（保存していない）。Plans と Clips は同じ順。診断が 1 つでもあれば、どちらも空。
    /// 使い終えたら Dispose で、保存していないクリップを捨てる。保存してアセットになったクリップは残す。
    /// </summary>
    public sealed class YakimaTankTrackClipBuild : IDisposable
    {
        public readonly List<YakimaTankTrackClipPlan> Plans = new List<YakimaTankTrackClipPlan>();
        public readonly List<AnimationClip> Clips = new List<AnimationClip>();
        public readonly List<YakimaTankTrackClipDiagnostic> Diagnostics = new List<YakimaTankTrackClipDiagnostic>();

        /// <summary>同じ操作で、設定のクリップの参照を外す側（作る側は含まない）。保存の直前の突き合わせでも、この側の割り当て済みのクリップを照合しない。</summary>
        public YakimaTankTrackSides Clearing;

        public bool Succeeded => Diagnostics.Count == 0;

        public AnimationClip Clip(YakimaTankTrackSides side)
        {
            int index = Plans.FindIndex(plan => plan.Side == side);
            return index < 0 ? null : Clips[index];
        }

        public void Dispose()
        {
            foreach (AnimationClip clip in Clips.Where(clip => clip != null && !EditorUtility.IsPersistent(clip)))
            {
                Object.DestroyImmediate(clip);
            }

            Plans.Clear();
            Clips.Clear();
        }
    }

    /// <summary>
    /// 履帯のクリップ（#17）の、候補の列挙・確認の記録・再解決と検証、1 周期のクリップのメモリの中での組み立てと、保存の前の突き合わせ。
    /// 画面から独立していて、画面と試験が同じ処理を呼ぶ。設定とレシピは読むだけで、書き込みはしない（確認の記録はメモリのレシピだけ）。
    /// </summary>
    public static class YakimaTankTrackClipGenerator
    {
        public const float MaxWeight = 100f;
        public const string BlendShapePrefix = "blendShape.";

        /// <summary>クリップの長さ（秒）。位相 φ の時刻は φ × この長さ。</summary>
        public const float ClipLength = 1f;

        public static IEnumerable<YakimaTankTrackSides> Each(YakimaTankTrackSides sides)
        {
            if ((sides & YakimaTankTrackSides.Left) != 0)
            {
                yield return YakimaTankTrackSides.Left;
            }

            if ((sides & YakimaTankTrackSides.Right) != 0)
            {
                yield return YakimaTankTrackSides.Right;
            }
        }

        public static string Label(YakimaTankTrackSides sides)
        {
            switch (sides)
            {
                case YakimaTankTrackSides.Left:
                    return "左";
                case YakimaTankTrackSides.Right:
                    return "右";
                case YakimaTankTrackSides.Both:
                    return "左右";
                default:
                    return "（側なし）";
            }
        }

        public static SkinnedMeshRenderer Target(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackSides side)
        {
            return side == YakimaTankTrackSides.Left ? settings.leftTrackTarget : settings.rightTrackTarget;
        }

        public static AnimationClip Clip(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackSides side)
        {
            return side == YakimaTankTrackSides.Left ? settings.leftTrackClip : settings.rightTrackClip;
        }

        /// <summary>組み立てるクリップの名前。正規の出力（Track_L.anim・Track_R.anim）のファイル名と同じにする。</summary>
        public static string ClipName(YakimaTankTrackSides side)
        {
            switch (side)
            {
                case YakimaTankTrackSides.Left:
                    return "Track_L";
                case YakimaTankTrackSides.Right:
                    return "Track_R";
                default:
                    throw new ArgumentException("左か右の 1 つを指定してください: " + side, nameof(side));
            }
        }

        /// <summary>生成車両のルートから見たパス。元のモデルは車両のルートの子 Model になるので、モデルのルート自身なら Model。</summary>
        public static string BindingPath(Transform target, Transform modelRoot)
        {
            string relative = AnimationUtility.CalculateTransformPath(target, modelRoot);
            return string.IsNullOrEmpty(relative) ? YakimaTankSetupService.ModelName : YakimaTankSetupService.ModelName + "/" + relative;
        }

        public static EditorCurveBinding ShapeBinding(string bindingPath, string shape)
        {
            return EditorCurveBinding.FloatCurve(bindingPath, typeof(SkinnedMeshRenderer), BlendShapePrefix + shape);
        }

        /// <summary>
        /// アニメーションのパスで対象が 1 つに決まらない理由。決まれば null。
        /// アニメーションのパスは名前を「/」でつないだだけで、設定のパスの「名前[番号]」のような区別がないため、途中に同じ名前の兄弟があれば決まらない。
        /// </summary>
        public static string BindingPathProblem(Transform target, Transform modelRoot)
        {
            // 同じ GameObject に同じ型の Renderer が 2 つある場合は確かめない。Unity は 1 つの GameObject に Renderer を 1 つしか付けられない。
            for (Transform current = target; current != null && current != modelRoot; current = current.parent)
            {
                if (current.name.IndexOf('/') >= 0)
                {
                    return $"名前「{current.name}」に「/」があり、パスの区切りと区別できません";
                }

                Transform parent = current.parent;
                int sameName = parent == null ? 1 : parent.Cast<Transform>().Count(sibling => sibling.name == current.name);
                if (sameName > 1)
                {
                    return $"{Describe(YakimaTankModelPaths.GetPath(parent, modelRoot))} の下に、同じ名前「{current.name}」が {sameName} 個あります";
                }
            }

            return null;
        }

        public static string[] ListShapes(SkinnedMeshRenderer renderer)
        {
            Mesh mesh = renderer == null ? null : renderer.sharedMesh;
            return mesh == null ? new string[0] : Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName).ToArray();
        }

        /// <summary>元のモデルの中の SkinnedMeshRenderer を、階層の順に並べる。</summary>
        public static List<YakimaTankTrackTargetCandidate> ListTargets(GameObject model)
        {
            if (model == null)
            {
                return new List<YakimaTankTrackTargetCandidate>();
            }

            return model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(renderer => new YakimaTankTrackTargetCandidate
            {
                Renderer = renderer,
                ModelPath = YakimaTankModelPaths.GetPath(renderer.transform, model.transform),
                BindingPath = BindingPath(renderer.transform, model.transform),
                Shapes = ListShapes(renderer),
                PathProblem = BindingPathProblem(renderer.transform, model.transform)
            }).ToList();
        }

        /// <summary>
        /// 利用者が確かめた今のモデル・対象・メッシュを、レシピの側に記録する（メモリだけ。保存しない）。
        /// シェイプとポーズは変えない。
        /// </summary>
        public static void Confirm(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackClipRecipe recipe, YakimaTankTrackSides sides)
        {
            foreach (YakimaTankTrackSides side in Each(sides))
            {
                YakimaTankTrackClipSideRecipe input = recipe.Side(side);
                GameObject model = settings.modelPrefab;
                SkinnedMeshRenderer target = Target(settings, side);
                input.model = YakimaTankAssetIdentity.Of(model);
                input.targetPath = model != null && target != null ? YakimaTankModelPaths.GetPath(target.transform, model.transform) : string.Empty;
                input.mesh = YakimaTankAssetIdentity.Of(target != null ? target.sharedMesh : null);
            }
        }

        /// <summary>
        /// 今の設定とモデルで、レシピの選んだ側を解く。シェイプは名前で探し、メッシュの中の番号は使わない。
        /// 書き込み先は、左右で重ならないことと、片側だけ作るときは反対側に割り当て済みのクリップと重ならないことを確かめる。
        /// 反対側が clearing（同じ操作で参照を外す側）に入っていれば、そのクリップは照合しない。
        /// </summary>
        public static YakimaTankTrackClipResolution Resolve(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipRecipe recipe,
            YakimaTankTrackSides sides,
            YakimaTankTrackSides clearing = YakimaTankTrackSides.None)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (recipe == null)
            {
                throw new ArgumentNullException(nameof(recipe));
            }

            var resolution = new YakimaTankTrackClipResolution();
            void Add(YakimaTankTrackSides at, YakimaTankTrackClipProblem problem, string message) =>
                resolution.Diagnostics.Add(new YakimaTankTrackClipDiagnostic { Sides = at, Problem = problem, Message = message });

            sides &= YakimaTankTrackSides.Both;
            if (recipe.settings != settings)
            {
                Add(sides, YakimaTankTrackClipProblem.NotOwner, NotOwnerMessage(recipe, sides));
                return resolution;
            }

            if (sides == YakimaTankTrackSides.None)
            {
                Add(sides, YakimaTankTrackClipProblem.NoSide, "作る側（左・右・両側）を選んでください。");
                return resolution;
            }

            if (settings.modelPrefab == null)
            {
                Add(sides, YakimaTankTrackClipProblem.NoModel, $"{Label(sides)}：元のモデルがありません。手順1「モデルと部位」で、元のモデルを選んでください。");
                return resolution;
            }

            foreach (YakimaTankTrackSides side in Each(sides))
            {
                YakimaTankTrackClipPlan plan = ResolveSide(settings, recipe.Side(side), side, Add);
                if (plan != null)
                {
                    resolution.Plans.Add(plan);
                }
            }

            if (resolution.Succeeded)
            {
                CheckOverlap(settings, resolution.Plans.Select(plan => (plan.Side, plan.Bindings)).ToList(), clearing, Add);
            }

            if (!resolution.Succeeded)
            {
                resolution.Plans.Clear();
            }

            return resolution;
        }

        /// <summary>テストで、側ごとのクリップを組み立てた直後に失敗させるための口（組み立てたクリップを受け取る）。</summary>
        internal static Action<AnimationClip> AfterClipForTests;

        /// <summary>
        /// レシピの選んだ側を解き、側ごとに 1 周期のクリップをメモリの中に組み立てる（保存しない）。両側を選べば 2 本とも組み立ててから、
        /// 保存の前の突き合わせ（<see cref="CheckClips"/>）を通す。解けないか突き合わせで誤りがあれば、組み立てたクリップを捨てて診断だけを返す。
        /// 途中で例外が出れば、組み立てたクリップを捨ててから例外をそのまま投げる。clearing は <see cref="Resolve"/> と同じで、結果にも残す。
        /// </summary>
        public static YakimaTankTrackClipBuild Build(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipRecipe recipe,
            YakimaTankTrackSides sides,
            YakimaTankTrackSides clearing = YakimaTankTrackSides.None)
        {
            YakimaTankTrackClipResolution resolution = Resolve(settings, recipe, sides, clearing);
            var build = new YakimaTankTrackClipBuild { Clearing = clearing & ~sides & YakimaTankTrackSides.Both };
            if (!resolution.Succeeded)
            {
                build.Diagnostics.AddRange(resolution.Diagnostics);
                return build;
            }

            try
            {
                foreach (YakimaTankTrackClipPlan plan in resolution.Plans)
                {
                    // カーブを書く前に結果へ入れる。書いている途中の例外でも、作ったクリップを Dispose で捨てられるようにするため。
                    var clip = new AnimationClip { name = ClipName(plan.Side) };
                    build.Plans.Add(plan);
                    build.Clips.Add(clip);
                    WriteCurves(clip, plan);
                    AfterClipForTests?.Invoke(clip);
                }

                build.Diagnostics.AddRange(CheckClips(settings, build));
            }
            catch
            {
                // 例外では結果が呼び出し元へ返らず、呼び出し元は Dispose できない。
                build.Dispose();
                throw;
            }

            if (!build.Succeeded)
            {
                build.Dispose();
            }

            return build;
        }

        /// <summary>
        /// ポーズ i（0 から N 個）を i/N 秒、終端を 1 秒に置き、各区間を線形でつなぐ。時刻はフレームに丸めない。
        /// 終端から先頭へ戻す区間は足さない（ループで 1 秒から 0 秒へ移る）。
        /// </summary>
        private static void WriteCurves(AnimationClip clip, YakimaTankTrackClipPlan plan)
        {
            int count = plan.Poses.Length;
            for (int shape = 0; shape < plan.Bindings.Length; shape++)
            {
                var keys = new Keyframe[count + 1];
                for (int i = 0; i < count; i++)
                {
                    keys[i] = new Keyframe(i / (float)count * ClipLength, plan.Poses[i][shape]);
                }

                keys[count] = new Keyframe(ClipLength, plan.EndPose[shape]);
                var curve = new AnimationCurve(keys);
                for (int key = 0; key < curve.length; key++)
                {
                    AnimationUtility.SetKeyLeftTangentMode(curve, key, AnimationUtility.TangentMode.Linear);
                    AnimationUtility.SetKeyRightTangentMode(curve, key, AnimationUtility.TangentMode.Linear);
                }

                AnimationUtility.SetEditorCurve(clip, plan.Bindings[shape], curve);
            }

            AnimationClipSettings clipSettings = AnimationUtility.GetAnimationClipSettings(clip);
            clipSettings.loopTime = true;
            AnimationUtility.SetAnimationClipSettings(clip, clipSettings);
        }

        /// <summary>
        /// 保存の前に、組み立てたクリップの書き込み先を突き合わせる。保存（E4）と設定への適用（E5）は、保存の直前にもう一度呼ぶ。
        /// 各クリップは解いた結果の書き込み先だけを持ち（反対側・Transform・参照のカーブとイベントはない）、
        /// 今の元のモデルを生成車両の形（ルートの子 Model）に置くと、どの書き込み先もその側の今の対象のシェイプに結び付き、
        /// 左右、または作る側と反対側に割り当て済みのクリップで重ならない（反対側が組み立ての結果の Clearing に入っていれば照合しない）。
        /// </summary>
        public static List<YakimaTankTrackClipDiagnostic> CheckClips(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackClipBuild build)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (build == null)
            {
                throw new ArgumentNullException(nameof(build));
            }

            var diagnostics = new List<YakimaTankTrackClipDiagnostic>();
            void Add(YakimaTankTrackSides at, YakimaTankTrackClipProblem problem, string message) =>
                diagnostics.Add(new YakimaTankTrackClipDiagnostic { Sides = at, Problem = problem, Message = message });

            for (int i = 0; i < build.Plans.Count; i++)
            {
                CheckClip(build.Plans[i], build.Clips[i], Add);
            }

            if (diagnostics.Count > 0)
            {
                return diagnostics;
            }

            CheckTargets(settings, build.Plans, Add);
            CheckOverlap(settings, build.Plans.Select((plan, i) => (plan.Side, Written(build.Clips[i]))).ToList(), build.Clearing, Add);
            return diagnostics;
        }

        private static void CheckClip(YakimaTankTrackClipPlan plan, AnimationClip clip, Action<YakimaTankTrackSides, YakimaTankTrackClipProblem, string> add)
        {
            string label = Label(plan.Side);
            if (clip == null)
            {
                add(plan.Side, YakimaTankTrackClipProblem.ClipMismatch, $"{label}のクリップがありません。組み立て直してください。");
                return;
            }

            EditorCurveBinding[] written = Written(clip);
            HashSet<string> planned = new HashSet<string>(plan.Bindings.Select(Key));
            HashSet<string> present = new HashSet<string>(written.Select(Key));
            var found = new List<string>();
            found.AddRange(written.Where(binding => !planned.Contains(Key(binding))).Select(binding => "余分なカーブ " + DescribeBinding(binding)));
            found.AddRange(plan.Bindings.Where(binding => !present.Contains(Key(binding))).Select(binding => "足りないカーブ " + DescribeBinding(binding)));
            int events = AnimationUtility.GetAnimationEvents(clip).Length;
            if (events > 0)
            {
                found.Add($"イベント {events} 個");
            }

            if (found.Count > 0)
            {
                add(plan.Side, YakimaTankTrackClipProblem.ClipMismatch,
                    $"{label}のクリップ「{clip.name}」が、解いた結果と合いません：{string.Join("、", found)}。履帯のクリップは、選んだシェイプのカーブだけを持ちます。組み立て直してください。");
            }
        }

        private static void CheckTargets(
            YakimaTankSetupSettingsV0_8 settings,
            IReadOnlyList<YakimaTankTrackClipPlan> plans,
            Action<YakimaTankTrackSides, YakimaTankTrackClipProblem, string> add)
        {
            if (plans.Count == 0)
            {
                return;
            }

            GameObject model = settings.modelPrefab;
            if (model == null)
            {
                YakimaTankTrackSides sides = plans.Aggregate(YakimaTankTrackSides.None, (all, plan) => all | plan.Side);
                add(sides, YakimaTankTrackClipProblem.NoModel, $"{Label(sides)}：元のモデルがありません。手順1「モデルと部位」で、元のモデルを選んでください。");
                return;
            }

            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = YakimaTankSetupService.CreateInScene(preview, "Vehicle");
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(model, root.transform);
                instance.name = YakimaTankSetupService.ModelName;
                foreach (YakimaTankTrackClipPlan plan in plans)
                {
                    string label = Label(plan.Side);
                    SkinnedMeshRenderer target = Target(settings, plan.Side);
                    string[] unbound = plan.Bindings.Where(binding => !BindsTo(root, binding, target)).Select(DescribeBinding).ToArray();
                    if (unbound.Length > 0)
                    {
                        add(plan.Side, YakimaTankTrackClipProblem.BindingUnresolved,
                            $"{label}：元のモデル「{model.name}」を車両に置くと、書き込み先が{label}の履帯の対象{(target == null ? "（なし）" : $"「{target.name}」")}のシェイプに結び付きません：{string.Join("、", unbound)}。" +
                            "組み立てた後に、モデル・対象・シェイプが変わりました。確かめ直してから作り直してください。");
                    }
                }
            }
            finally
            {
                // Generate と違い、片付けを遅らせない。元のモデルを置くだけで、UdonSharp の部品を足さないため。
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        /// <summary>書き込み先が、車両のルートから見て対象の Renderer に結び付き、Animation ウィンドウの Add Property の候補にもある。</summary>
        private static bool BindsTo(GameObject root, EditorCurveBinding binding, SkinnedMeshRenderer target)
        {
            if (target == null || !(AnimationUtility.GetAnimatedObject(root, binding) is SkinnedMeshRenderer renderer))
            {
                return false;
            }

            return PrefabUtility.GetCorrespondingObjectFromSource(renderer) == target &&
                   AnimationUtility.GetAnimatableBindings(renderer.gameObject, root).Any(offered => Key(offered) == Key(binding));
        }

        private static YakimaTankTrackClipPlan ResolveSide(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipSideRecipe input,
            YakimaTankTrackSides side,
            Action<YakimaTankTrackSides, YakimaTankTrackClipProblem, string> add)
        {
            string label = Label(side);
            bool failed = false;
            void Fail(YakimaTankTrackClipProblem problem, string message)
            {
                failed = true;
                add(side, problem, message);
            }

            GameObject model = settings.modelPrefab;
            SkinnedMeshRenderer target = Target(settings, side);
            if (target == null)
            {
                Fail(YakimaTankTrackClipProblem.NoTarget, NoTargetMessage(model, input, label));
                return null;
            }

            if (!YakimaTankSetupValidator.BelongsTo(target.transform, model, AssetDatabase.GetAssetPath(model)))
            {
                Fail(YakimaTankTrackClipProblem.TargetOutsideModel,
                    $"{label}の履帯の対象「{target.name}」が、今の元のモデル「{model.name}」の中にありません。モデルを差し替えたときは、手順1で{label}の履帯の対象を選び直してください。");
                return null;
            }

            string targetPath = YakimaTankModelPaths.GetPath(target.transform, model.transform);
            string where = Describe(targetPath);
            Mesh mesh = target.sharedMesh;
            if (mesh == null || mesh.blendShapeCount == 0)
            {
                Fail(YakimaTankTrackClipProblem.NoShapes, $"{label}の履帯の対象 {where} に、シェイプキーのあるメッシュがありません。手順1で、シェイプキーのある SkinnedMeshRenderer を選んでください。");
                return null;
            }

            string pathProblem = BindingPathProblem(target.transform, model.transform);
            if (pathProblem != null)
            {
                Fail(YakimaTankTrackClipProblem.AmbiguousPath,
                    $"{label}の履帯の対象 {where} は、アニメーションのパスで 1 つに決まりません。{pathProblem}。手順1で、名前の重ならない対象に変えてください。");
                return null;
            }

            if (!input.IsConfirmed)
            {
                Fail(YakimaTankTrackClipProblem.NotConfirmed, $"{label}の対象とシェイプを、まだ確かめていません。");
            }
            else if (!input.model.SameAs(YakimaTankAssetIdentity.Of(model)))
            {
                Fail(YakimaTankTrackClipProblem.ModelChanged, $"{label}：元のモデルが「{input.model.name}」から「{model.name}」に変わりました。シェイプとポーズを確かめ直してください。");
            }
            else if (input.targetPath != targetPath)
            {
                Fail(YakimaTankTrackClipProblem.TargetChanged, $"{label}：対象が {Describe(input.targetPath)} から {where} に変わりました。シェイプとポーズを確かめ直してください。");
            }
            else if (!input.mesh.SameAs(YakimaTankAssetIdentity.Of(mesh)))
            {
                Fail(YakimaTankTrackClipProblem.MeshChanged, $"{label}：{where} のメッシュが「{input.mesh.name}」から「{mesh.name}」に変わりました。シェイプとポーズを確かめ直してください。");
            }

            string[] meshShapes = ListShapes(target);
            if (input.shapes.Count == 0)
            {
                Fail(YakimaTankTrackClipProblem.NoShapesAdopted, $"{label}：使うシェイプを選んでください。{where} のシェイプ: {string.Join("、", meshShapes)}");
                return null;
            }

            foreach (string name in input.shapes.GroupBy(name => name).Where(group => group.Count() > 1).Select(group => group.Key))
            {
                Fail(YakimaTankTrackClipProblem.DuplicateShape, $"{label}：シェイプ「{name}」を 2 回以上選んでいます。");
            }

            foreach (string name in input.shapes.Distinct())
            {
                int count = meshShapes.Count(shape => shape == name);
                if (count == 0)
                {
                    Fail(YakimaTankTrackClipProblem.ShapeMissing,
                        $"{label}：{where} のメッシュ「{mesh.name}」に、シェイプ「{name}」がありません。名前が変わったか、消えました。今のシェイプ: {string.Join("、", meshShapes)}");
                }
                else if (count > 1)
                {
                    Fail(YakimaTankTrackClipProblem.ShapeAmbiguous, $"{label}：{where} のメッシュ「{mesh.name}」に、シェイプ「{name}」が {count} 個あり、1 つに決まりません。");
                }
            }

            CheckPoses(input, label, Fail);
            if (failed)
            {
                return null;
            }

            string bindingPath = BindingPath(target.transform, model.transform);
            return new YakimaTankTrackClipPlan
            {
                Side = side,
                Target = target,
                BindingPath = bindingPath,
                Shapes = input.shapes.ToArray(),
                Bindings = input.shapes.Select(name => ShapeBinding(bindingPath, name)).ToArray(),
                Poses = input.poses.Select(pose => pose.weights.ToArray()).ToArray(),
                EndPose = (input.useEndPose ? input.endPose : input.poses[0]).weights.ToArray()
            };
        }

        private static void CheckPoses(YakimaTankTrackClipSideRecipe input, string label, Action<YakimaTankTrackClipProblem, string> fail)
        {
            int count = input.poses.Count;
            if (count == 0)
            {
                fail(YakimaTankTrackClipProblem.TooFewPoses, $"{label}：ポーズがありません。前進の順に 2 つ以上並べてください。");
                return;
            }

            bool CheckPose(YakimaTankTrackClipPose pose, string what)
            {
                if (pose == null || pose.weights.Count != input.shapes.Count)
                {
                    fail(YakimaTankTrackClipProblem.PoseSize, $"{label}：{what}の重みが {pose?.weights.Count ?? 0} 個で、選んだシェイプ（{input.shapes.Count} 個）と数が合いません。");
                    return false;
                }

                for (int i = 0; i < pose.weights.Count; i++)
                {
                    float weight = pose.weights[i];
                    if (!YakimaTankSetupValidator.IsFinite(weight) || weight < 0f || weight > MaxWeight)
                    {
                        fail(YakimaTankTrackClipProblem.InvalidWeight, $"{label}：{what}の「{input.shapes[i]}」の重み {weight} を、0〜{MaxWeight} にしてください。");
                    }
                }

                return true;
            }

            bool sized = true;
            for (int i = 0; i < count; i++)
            {
                sized &= CheckPose(input.poses[i], $"{i + 1} 番目のポーズ");
            }

            if (input.useEndPose)
            {
                sized &= CheckPose(input.endPose, "終端のポーズ");
            }

            if (!sized)
            {
                return;
            }

            if (count == 1 && !input.useEndPose)
            {
                fail(YakimaTankTrackClipProblem.TooFewPoses, $"{label}：ポーズが 1 つだけで、終端も同じなので動きません。ポーズを 2 つ以上にするか、終端だけ別の重みにしてください。");
                return;
            }

            for (int i = 0; i < count; i++)
            {
                for (int j = i + 1; j < count; j++)
                {
                    if (input.poses[i].weights.SequenceEqual(input.poses[j].weights))
                    {
                        fail(YakimaTankTrackClipProblem.SamePoses, $"{label}：{i + 1} 番目と {j + 1} 番目のポーズが同じです。ポーズはそれぞれ違う重みにしてください（同じだと、止まるか戻って見えます）。");
                    }
                }
            }

            if (input.useEndPose && input.poses[count - 1].weights.SequenceEqual(input.endPose.weights))
            {
                fail(YakimaTankTrackClipProblem.SamePoses, $"{label}：最後（{count} 番目）のポーズと終端のポーズが同じで、その間が止まって見えます。");
            }
        }

        /// <summary>
        /// 作る側の書き込み先が、左右で重ならないことと、片側だけ作るときは反対側に割り当て済みのクリップと重ならないことを確かめる。
        /// 解く前の入力（Resolve）と、組み立てたクリップ（CheckClips）の両方に使う。
        /// </summary>
        private static void CheckOverlap(
            YakimaTankSetupSettingsV0_8 settings,
            IReadOnlyList<(YakimaTankTrackSides side, EditorCurveBinding[] bindings)> made,
            YakimaTankTrackSides clearing,
            Action<YakimaTankTrackSides, YakimaTankTrackClipProblem, string> add)
        {
            if (made.Count == 0)
            {
                return;
            }

            if (made.Count == 2)
            {
                HashSet<string> right = new HashSet<string>(made[1].bindings.Select(Key));
                foreach (EditorCurveBinding binding in made[0].bindings.Where(binding => right.Contains(Key(binding))))
                {
                    add(YakimaTankTrackSides.Both, YakimaTankTrackClipProblem.DuplicateBinding,
                        $"左右が同じ書き込み先を持ちます：対象 {binding.path} のシェイプ「{ShapeName(binding)}」（{binding.propertyName}）。左右で別のシェイプにしてください。");
                }

                return;
            }

            (YakimaTankTrackSides side, EditorCurveBinding[] bindings) = made[0];
            YakimaTankTrackSides other = side == YakimaTankTrackSides.Left ? YakimaTankTrackSides.Right : YakimaTankTrackSides.Left;

            // 同じ操作で参照を外す側のクリップは、車両に残らないので照合しない（SPEC §1.4 が照合するのは残す側だけ）。
            if ((clearing & other) != YakimaTankTrackSides.None)
            {
                return;
            }

            AnimationClip otherClip = Clip(settings, other);
            if (otherClip == null)
            {
                return;
            }

            HashSet<string> kept = new HashSet<string>(Written(otherClip).Select(Key));
            foreach (EditorCurveBinding binding in bindings.Where(binding => kept.Contains(Key(binding))))
            {
                add(YakimaTankTrackSides.Both, YakimaTankTrackClipProblem.DuplicateBinding,
                    $"左右の書き込み先が重なります：{Label(side)}の対象 {binding.path} のシェイプ「{ShapeName(binding)}」（{binding.propertyName}）を、{Label(other)}に割り当て済みのクリップ「{otherClip.name}」も書きます。" +
                    $"{Label(side)}で別のシェイプにするか、{Label(other)}のクリップを見直してください。");
            }
        }

        /// <summary>クリップのすべての書き込み先（float と参照のカーブ）。</summary>
        private static EditorCurveBinding[] Written(AnimationClip clip)
        {
            return AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)).ToArray();
        }

        internal static string NotOwnerMessage(YakimaTankTrackClipRecipe recipe, YakimaTankTrackSides sides)
        {
            return $"{Label(sides)}：このレシピは別の設定（{(recipe.settings == null ? "なし" : recipe.settings.name)}）のものです。";
        }

        private static string NoTargetMessage(GameObject model, YakimaTankTrackClipSideRecipe input, string label)
        {
            string previous = string.IsNullOrEmpty(input.targetPath) ? string.Empty : $"前に確かめた対象は {Describe(input.targetPath)} です。";
            List<YakimaTankTrackTargetCandidate> candidates = ListTargets(model).Where(candidate => candidate.Shapes.Length > 0).ToList();
            string offered = candidates.Count == 0
                ? "元のモデルに、シェイプキーのある SkinnedMeshRenderer がありません。"
                : "候補: " + string.Join("、", candidates.Select(candidate => $"{Describe(candidate.ModelPath)}（シェイプ {candidate.Shapes.Length} 個）"));
            return $"{label}の履帯の対象が空です。{previous}手順1「モデルと部位」で、{label}の履帯の SkinnedMeshRenderer を選んでください。{offered}";
        }

        internal static string Key(EditorCurveBinding binding)
        {
            return binding.path + "\n" + binding.type?.FullName + "\n" + binding.propertyName;
        }

        private static string ShapeName(EditorCurveBinding binding)
        {
            return binding.propertyName.StartsWith(BlendShapePrefix, StringComparison.Ordinal)
                ? binding.propertyName.Substring(BlendShapePrefix.Length)
                : binding.propertyName;
        }

        private static string Describe(string modelPath)
        {
            return string.IsNullOrEmpty(modelPath) ? "(モデルのルート)" : modelPath;
        }

        internal static string DescribeBinding(EditorCurveBinding binding)
        {
            return $"{(string.IsNullOrEmpty(binding.path) ? "(車両のルート)" : binding.path)} の {binding.type?.Name}「{binding.propertyName}」";
        }
    }
}
