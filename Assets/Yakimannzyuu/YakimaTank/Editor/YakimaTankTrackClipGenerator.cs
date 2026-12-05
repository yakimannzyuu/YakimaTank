using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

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
        DuplicateBinding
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
    /// 履帯のクリップ（#17）の、候補の列挙・確認の記録・再解決と検証。画面から独立していて、画面と試験が同じ処理を呼ぶ。
    /// 設定とレシピは読むだけで、書き込みはしない（確認の記録はメモリのレシピだけ）。
    /// </summary>
    public static class YakimaTankTrackClipGenerator
    {
        public const float MaxWeight = 100f;
        public const string BlendShapePrefix = "blendShape.";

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

        public static SkinnedMeshRenderer Target(YakimaTankSetupSettings settings, YakimaTankTrackSides side)
        {
            return side == YakimaTankTrackSides.Left ? settings.leftTrackTarget : settings.rightTrackTarget;
        }

        public static AnimationClip Clip(YakimaTankSetupSettings settings, YakimaTankTrackSides side)
        {
            return side == YakimaTankTrackSides.Left ? settings.leftTrackClip : settings.rightTrackClip;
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
        public static void Confirm(YakimaTankSetupSettings settings, YakimaTankTrackClipRecipe recipe, YakimaTankTrackSides sides)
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
        /// </summary>
        public static YakimaTankTrackClipResolution Resolve(YakimaTankSetupSettings settings, YakimaTankTrackClipRecipe recipe, YakimaTankTrackSides sides)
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
                Add(sides, YakimaTankTrackClipProblem.NotOwner, $"{Label(sides)}：このレシピは別の設定（{(recipe.settings == null ? "なし" : recipe.settings.name)}）のものです。");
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
                CheckBindings(settings, resolution.Plans, Add);
            }

            if (!resolution.Succeeded)
            {
                resolution.Plans.Clear();
            }

            return resolution;
        }

        private static YakimaTankTrackClipPlan ResolveSide(
            YakimaTankSetupSettings settings,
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

        private static void CheckBindings(
            YakimaTankSetupSettings settings,
            List<YakimaTankTrackClipPlan> plans,
            Action<YakimaTankTrackSides, YakimaTankTrackClipProblem, string> add)
        {
            if (plans.Count == 2)
            {
                HashSet<string> right = new HashSet<string>(plans[1].Bindings.Select(Key));
                foreach (EditorCurveBinding binding in plans[0].Bindings.Where(binding => right.Contains(Key(binding))))
                {
                    add(YakimaTankTrackSides.Both, YakimaTankTrackClipProblem.DuplicateBinding,
                        $"左右が同じ書き込み先を持ちます：対象 {binding.path} のシェイプ「{ShapeName(binding)}」（{binding.propertyName}）。左右で別のシェイプにしてください。");
                }

                return;
            }

            YakimaTankTrackClipPlan plan = plans[0];
            YakimaTankTrackSides other = plan.Side == YakimaTankTrackSides.Left ? YakimaTankTrackSides.Right : YakimaTankTrackSides.Left;
            AnimationClip otherClip = Clip(settings, other);
            if (otherClip == null)
            {
                return;
            }

            HashSet<string> kept = new HashSet<string>(AnimationUtility.GetCurveBindings(otherClip)
                .Concat(AnimationUtility.GetObjectReferenceCurveBindings(otherClip))
                .Select(Key));
            foreach (EditorCurveBinding binding in plan.Bindings.Where(binding => kept.Contains(Key(binding))))
            {
                add(YakimaTankTrackSides.Both, YakimaTankTrackClipProblem.DuplicateBinding,
                    $"左右の書き込み先が重なります：{Label(plan.Side)}の対象 {binding.path} のシェイプ「{ShapeName(binding)}」（{binding.propertyName}）を、{Label(other)}に割り当て済みのクリップ「{otherClip.name}」も書きます。" +
                    $"{Label(plan.Side)}で別のシェイプにするか、{Label(other)}のクリップを見直してください。");
            }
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

        private static string Key(EditorCurveBinding binding)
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
    }
}
