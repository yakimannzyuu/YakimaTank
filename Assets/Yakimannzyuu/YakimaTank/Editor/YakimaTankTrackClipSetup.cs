using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Sides = Yakimannzyuu.YakimaTank.Editor.YakimaTankTrackSides;

namespace Yakimannzyuu.YakimaTank.Editor
{
    [Serializable]
    internal sealed class YakimaTankTrackClipChoice
    {
        public SkinnedMeshRenderer target;
        public string shape;
    }

    internal static class YakimaTankTrackClipSetup
    {
        private static readonly Regex CamelCase = new Regex("([a-z])([A-Z])", RegexOptions.CultureInvariant);
        private static readonly Regex WordBoundary = new Regex("[^a-z]+", RegexOptions.CultureInvariant);
        private static readonly string[] TrackWords = { "track", "tracks", "tread", "treads", "caterpillar", "caterpillars" };

        internal static YakimaTankTrackTargetCandidate[] Candidates(GameObject model)
        {
            return Candidates(YakimaTankTrackClipGenerator.ListTargets(model));
        }

        /// <summary>調べ済みの対象（<see cref="YakimaTankTrackClipGenerator.ListTargets"/>）のうち、クリップを作れる物。</summary>
        internal static YakimaTankTrackTargetCandidate[] Candidates(IReadOnlyList<YakimaTankTrackTargetCandidate> targets)
        {
            return targets
                .Where(candidate => candidate.PathProblem == null && candidate.Shapes.Length > 0)
                .GroupBy(candidate => candidate.BindingPath)
                .Where(group => group.Count() == 1)
                .Select(group => group.Single())
                .ToArray();
        }

        internal static YakimaTankTrackClipChoice Suggest(
            IReadOnlyList<YakimaTankTrackTargetCandidate> candidates, Sides side,
            SkinnedMeshRenderer configured, YakimaTankTrackClipSideRecipe stored)
        {
            if (configured != null)
            {
                var candidate = candidates.FirstOrDefault(item => item.Renderer == configured);
                return new YakimaTankTrackClipChoice { target = configured, shape = ShapeFor(candidate, stored) };
            }

            var matches = candidates.Where(candidate => IsSideTrack(candidate.ModelPath, side)).Take(2).ToArray();
            if (matches.Length != 1)
            {
                return new YakimaTankTrackClipChoice();
            }

            return new YakimaTankTrackClipChoice { target = matches[0].Renderer, shape = ShapeFor(matches[0], stored) };
        }

        private static string ShapeFor(YakimaTankTrackTargetCandidate candidate, YakimaTankTrackClipSideRecipe stored)
        {
            if (candidate == null)
            {
                return null;
            }

            if (stored != null && stored.IsConfirmed)
            {
                return stored.targetPath == candidate.ModelPath && stored.shapes?.Count == 1 &&
                    YakimaTankAssetIdentity.Of(candidate.Renderer.sharedMesh).SameAs(stored.mesh) &&
                    candidate.Shapes.Count(shape => shape == stored.shapes[0]) == 1
                    ? stored.shapes[0] : null;
            }

            return SuggestShape(candidate.Shapes);
        }

        internal static string SuggestShape(IEnumerable<string> shapes)
        {
            var matches = shapes.Where(IsForwardShape).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        private static bool IsForwardShape(string shape)
        {
            // Unity may expose an FBX channel with its deformer name as a prefix.
            string channel = shape.Substring(shape.LastIndexOf('.') + 1);
            return string.Equals(channel, "toward", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(channel, "forward", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// <see cref="Suggest"/> か利用者の選択でシェイプが決まらず、クリップを自動で作らない理由。作る候補があれば null。
        /// <paramref name="targets"/> は今のモデルの対象の全部、<paramref name="chosen"/> は、利用者が「クリップ作成」で選んだ結果か。
        /// </summary>
        internal static string NoClipReason(IReadOnlyList<YakimaTankTrackTargetCandidate> targets, Sides side, YakimaTankTrackClipChoice selection,
            YakimaTankTrackClipSideRecipe stored, bool chosen)
        {
            if (!string.IsNullOrEmpty(selection.shape))
            {
                return null;
            }

            YakimaTankTrackTargetCandidate[] candidates = Candidates(targets);
            if (selection.target != null)
            {
                var candidate = candidates.FirstOrDefault(item => item.Renderer == selection.target);
                string shape = candidate == null ? null : ShapeProblem(candidate.Shapes);
                return candidate == null ? UnusableTargetReason(targets, selection.target)
                    : chosen && shape == null ? "「クリップ作成」で「使わない」を選んでいます。"
                    : !chosen && stored != null && stored.IsConfirmed ? $"前に作ったときの対象・メッシュ・シェイプと、今の対象（{candidate.BindingPath}）が合いません。"
                    : $"対象（{candidate.BindingPath}）の前進のシェイプが、名前から決まりません。{shape}{ShapeRule}";
            }

            if (chosen)
            {
                return "「クリップ作成」で対象を「未選択」にしています。";
            }

            if (candidates.Length == 0)
            {
                string[] unusable = TracksFirst(targets.Where(item => item.Shapes.Length > 0))
                    .Select(item => $"\n・{item.BindingPath}：{item.PathProblem ?? "同じパスの部位がほかにあります"}").ToArray();
                return unusable.Length == 0
                    ? "元のモデルに、シェイプキーのある SkinnedMeshRenderer がありません。"
                    : "シェイプキーのある部位はありますが、アニメーションのパスで 1 つに決まりません。" + Shown(unusable, string.Empty);
            }

            string label = YakimaTankTrackClipGenerator.Label(side);
            string[] matches = candidates.Where(candidate => IsSideTrack(candidate.ModelPath, side)).Select(candidate => candidate.BindingPath).ToArray();
            if (matches.Length > 0)
            {
                return $"名前が{label}の履帯に合う対象が {matches.Length} 個あり、1 つに決まりません（{Shown(matches, "、")}）。";
            }

            // 対象を選んだ後に同じ側がシェイプの名前でも外れることを、先に分かるようにする。
            return $"名前が{label}の履帯に合う対象がありません。モデルの中のパスに、履帯の語（Track・Tread・Caterpillar）と、" +
                $"{label}の語（{(side == Sides.Left ? "Left・L" : "Right・R")}）が、区切られた語として要ります。" +
                Shown(TracksFirst(candidates).Select(candidate => $"\n・{candidate.BindingPath}：{SideTrackProblem(candidate.ModelPath, side)}。{ShapeProblem(candidate.Shapes)}").ToArray(), string.Empty) +
                (candidates.Any(candidate => ShapeProblem(candidate.Shapes) != null) ? "\n" + ShapeRule : string.Empty);
        }

        private const int ShownItems = 5;
        private const string ShapeRule = "前進のシェイプは、名前の最後の「.」より後が Toward か Forward の物が 1 つだけのときに選びます。";

        /// <summary>履帯の語がある部位を先にし、ほかは階層の順のまま並べる。階層の順だけで切ると、肝心の履帯が「ほか」に隠れる。</summary>
        private static IEnumerable<YakimaTankTrackTargetCandidate> TracksFirst(IEnumerable<YakimaTankTrackTargetCandidate> items)
        {
            return items.OrderByDescending(item => Words(item.ModelPath).Any(TrackWords.Contains));
        }

        private static string[] Words(string path)
        {
            return WordBoundary.Split(CamelCase.Replace(path ?? string.Empty, "$1 $2").ToLowerInvariant());
        }

        private static string Shown(string[] items, string separator)
        {
            return string.Join(separator, items.Take(ShownItems)) + (items.Length > ShownItems ? $"{separator}（ほか {items.Length - ShownItems} 個）" : string.Empty);
        }

        /// <summary>前進のシェイプが 1 つに決まらない理由。決まれば null。</summary>
        private static string ShapeProblem(string[] shapes)
        {
            if (SuggestShape(shapes) != null)
            {
                return null;
            }

            string[] matches = shapes.Where(IsForwardShape).ToArray();
            return matches.Length == 0
                ? $"前進の名前のシェイプがありません（今のシェイプ：{Shown(shapes, "、")}）。"
                : $"前進の名前のシェイプが {matches.Length} 個あります（{Shown(matches, "、")}）。";
        }

        private static string UnusableTargetReason(IReadOnlyList<YakimaTankTrackTargetCandidate> targets, SkinnedMeshRenderer target)
        {
            var item = targets.FirstOrDefault(candidate => candidate.Renderer == target);
            return item == null ? $"対象（{target.name}）が、今のモデルの中にありません。"
                : item.Shapes.Length == 0 ? $"対象（{item.BindingPath}）に、シェイプキーがありません。"
                : $"対象（{item.BindingPath}）は、アニメーションのパスで 1 つに決まりません。{item.PathProblem ?? "同じパスの部位がほかにあります"}。";
        }

        private static bool IsSideTrack(string path, Sides side)
        {
            return SideTrackProblem(path, side) == null;
        }

        /// <summary>パスの語が、その側の履帯と合わない理由。合えば null。</summary>
        private static string SideTrackProblem(string path, Sides side)
        {
            string[] words = Words(path);
            bool left = words.Contains("left") || words.Contains("l");
            bool right = words.Contains("right") || words.Contains("r");
            var problems = new List<string>();
            if (!words.Any(TrackWords.Contains))
            {
                problems.Add("履帯の語がない");
            }

            if (left == right)
            {
                problems.Add(left ? "左と右の語が両方ある" : "左右の語がない");
            }
            else if (left != (side == Sides.Left))
            {
                problems.Add(left ? "左の語がある" : "右の語がある");
            }

            return problems.Count == 0 ? null : string.Join("・", problems);
        }

        /// <summary>
        /// 画面経由の生成（<see cref="GenerateVehicle"/>）の実行前の計画を作る（何も書かない）。
        /// 前段で書き込むもの（設定の保存、履帯クリップ素材とレシピ、設定への割当）を
        /// <see cref="YakimaTankGenerationPlan.FrontStageWrites"/> に分け、生成本体の候補は
        /// 直接生成の計画（<see cref="YakimaTankSetupService.Plan"/>）と同じ判定で作る。
        /// 前段の判定は <see cref="Apply"/> の通常経路（確認なし）に合わせる：
        /// すでにクリップがある側と、正規クリップがすでにある側は、前段では書かない。
        /// </summary>
        internal static YakimaTankGenerationPlan PlanVehicle(YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipChoice left, YakimaTankTrackClipChoice right,
            string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            return PlanVehicle(settings, left, right, root, out _);
        }

        /// <summary>
        /// <paramref name="frontStageSides"/> は、前段が履帯クリップを作って設定に割り当てる予定の側。
        /// 明示上書きの確認では、この側の履帯の項目（クリップ・対象・周期）だけを前段の意図した変更として扱う（RF-10）。
        /// </summary>
        private static YakimaTankGenerationPlan PlanVehicle(YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipChoice left, YakimaTankTrackClipChoice right,
            string root, out Sides frontStageSides)
        {
            frontStageSides = Sides.None;
            var frontStageWrites = new List<YakimaTankGenerationChange>();
            var extraDiagnostics = new List<SetupDiagnostic>();

            if (settings != null && EditorUtility.IsDirty(settings))
            {
                frontStageWrites.Add(new YakimaTankGenerationChange(
                    YakimaTankGenerationChangeKind.Update, YakimaTankGenerationTargetKind.Settings,
                    AssetDatabase.GetAssetPath(settings)));
            }

            // GenerateVehicle と同じく、検証に Error があれば前段の履帯クリップ適用はしない。
            bool hasErrors = YakimaTankSetupValidator.HasErrors(
                YakimaTankSetupValidator.Validate(settings));
            if (settings != null && !hasErrors)
            {
                var candidates = Candidates(settings.modelPrefab);
                YakimaTankTrackClipRecipe recipe = YakimaTankTrackClipRecipe.Find(settings, root);
                bool temporary = recipe == null;
                if (temporary)
                {
                    recipe = YakimaTankTrackClipRecipe.CreateFor(settings);
                }

                try
                {
                    bool assignsSettings = false;
                    foreach (Sides side in YakimaTankTrackClipGenerator.Each(Sides.Both))
                    {
                        var clip = YakimaTankTrackClipGenerator.Clip(settings, side);
                        var choice = side == Sides.Left ? left : right;
                        if (clip != null || string.IsNullOrEmpty(choice?.shape))
                        {
                            continue;
                        }

                        string label = YakimaTankTrackClipGenerator.Label(side);
                        string field = side == Sides.Left
                            ? nameof(settings.leftTrackClip)
                            : nameof(settings.rightTrackClip);
                        var candidate = candidates.FirstOrDefault(item => item.Renderer == choice.target);
                        if (candidate == null || candidate.Shapes.Count(shape => shape == choice.shape) != 1)
                        {
                            extraDiagnostics.Add(new SetupDiagnostic
                            {
                                Severity = SetupSeverity.Warning,
                                Field = field,
                                Message = $"{label}の履帯の対象とシェイプを選び直してください。"
                            });
                            continue;
                        }

                        var outputPlan = YakimaTankTrackClipAssets.Plan(settings, recipe, side, root);
                        if (!outputPlan.Succeeded)
                        {
                            extraDiagnostics.AddRange(outputPlan.Diagnostics.Select(item => new SetupDiagnostic
                            {
                                Severity = SetupSeverity.Warning,
                                Field = field,
                                Message = item.Message
                            }));
                            continue;
                        }

                        var output = outputPlan.Output(side);
                        if (output.Write == YakimaTankTrackClipWrite.Overwrite)
                        {
                            extraDiagnostics.Add(new SetupDiagnostic
                            {
                                Severity = SetupSeverity.Warning,
                                Field = field,
                                Message = $"{label}の履帯の正規クリップがすでにあります。履帯欄から明示的に作成・再生成できます。"
                            });
                            continue;
                        }

                        frontStageWrites.Add(new YakimaTankGenerationChange(
                            YakimaTankGenerationChangeKind.Create,
                            YakimaTankGenerationTargetKind.TrackClip, output.Path));
                        assignsSettings = true;
                        frontStageSides |= side;
                    }

                    if (assignsSettings)
                    {
                        string recipePath = YakimaTankTrackClipRecipe.PathFor(settings, root);
                        frontStageWrites.Add(new YakimaTankGenerationChange(
                            AssetDatabase.LoadMainAssetAtPath(recipePath) != null
                                ? YakimaTankGenerationChangeKind.Update
                                : YakimaTankGenerationChangeKind.Create,
                            YakimaTankGenerationTargetKind.TrackRecipe, recipePath));
                        frontStageWrites.Add(new YakimaTankGenerationChange(
                            YakimaTankGenerationChangeKind.Update,
                            YakimaTankGenerationTargetKind.Settings,
                            AssetDatabase.GetAssetPath(settings)));
                    }
                }
                finally
                {
                    if (temporary)
                    {
                        Object.DestroyImmediate(recipe);
                    }
                }
            }

            return YakimaTankGenerationPlan.Create(settings, frontStageWrites, extraDiagnostics);
        }

        internal static SetupResult GenerateVehicle(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackClipChoice left,
            YakimaTankTrackClipChoice right, out List<string> trackMessages, string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            return GenerateVehicle(settings, left, right, null, out trackMessages, root);
        }

        /// <summary>
        /// 画面経由の生成。出力先が旧出力の場合は、前段（設定保存・履帯クリップ適用）の前に
        /// 明示上書きの確認を確かめ、確認がない・確認後に変わった場合は前段も含めて何も書かない（2C-2、RF-10）。
        /// </summary>
        internal static SetupResult GenerateVehicle(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackClipChoice left,
            YakimaTankTrackClipChoice right, YakimaTankOverwriteConfirmation confirmation,
            out List<string> trackMessages, string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            // 型と設定版は、前段（設定保存・履帯クリップ適用）を含むすべての書き込みより先に確かめる（RF-01）。
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                trackMessages = new List<string>();
                var refused = new SetupResult { OutputPath = settings != null ? settings.outputPrefabPath : null, Error = unsupported };
                refused.Diagnostics.AddRange(YakimaTankSetupValidator.Validate(settings));
                return refused;
            }

            YakimaTankGenerationPlan plan = PlanVehicle(settings, left, right, root, out Sides frontStageSides);
            // 確認がない場合だけでなく、確認後に設定などが変わった場合も、
            // 前段（設定保存・履帯クリップ適用）の前に止める。
            string overwriteError =
                YakimaTankSetupService.OverwriteStopError(settings, plan, confirmation);
            if (overwriteError != null)
            {
                trackMessages = new List<string>();
                var stopped = new SetupResult
                {
                    OutputPath = plan.OutputPath,
                    RequiresExplicitOverwrite = true,
                    Error = overwriteError
                };
                stopped.Diagnostics.AddRange(plan.Diagnostics);
                return stopped;
            }

            AssetDatabase.SaveAssetIfDirty(settings);
            var diagnostics = YakimaTankSetupValidator.Validate(settings);
            trackMessages = YakimaTankSetupValidator.HasErrors(diagnostics)
                ? new List<string>() : Apply(settings, left, right, root: root);
            // 確認との照合では、計画の時点で前段が書く予定だった側の履帯の項目だけを、前段の意図した変更として扱う。
            // それ以外の項目と、対象・変更予定・配置の一覧は、確認時点と同じでなければ書き込まない（RF-10）。
            return YakimaTankSetupService.Generate(settings, confirmation, frontStageSides);
        }

        internal static List<string> Apply(
            YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackClipChoice left, YakimaTankTrackClipChoice right,
            Func<string, bool> confirmOverwrite = null, string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            var messages = new List<string>();
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported != null)
            {
                messages.Add("Error 履帯クリップ：" + unsupported);
                return messages;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                messages.Add("Edit Mode で履帯クリップを作成してください。");
                return messages;
            }

            var model = settings.modelPrefab;
            var candidates = Candidates(model);
            var selected = new Dictionary<Sides, YakimaTankTrackClipChoice>();
            var recipe = YakimaTankTrackClipRecipe.Find(settings, root);
            bool temporary = recipe == null;
            if (temporary)
            {
                recipe = YakimaTankTrackClipRecipe.CreateFor(settings);
            }

            try
            {
                var descriptions = new List<string>();
                var before = new List<(YakimaTankTrackClipOutput output, AnimationClip clip, float cycle, string path, Mesh mesh)>();
                var request = YakimaTankTrackClipApplyRequest.For(settings);
                foreach (Sides side in YakimaTankTrackClipGenerator.Each(Sides.Both))
                {
                    var clip = YakimaTankTrackClipGenerator.Clip(settings, side);
                    var choice = side == Sides.Left ? left : right;
                    if ((clip != null && confirmOverwrite == null) || string.IsNullOrEmpty(choice?.shape))
                    {
                        continue;
                    }

                    string label = YakimaTankTrackClipGenerator.Label(side);
                    var candidate = candidates.FirstOrDefault(item => item.Renderer == choice.target);
                    if (candidate == null || candidate.Shapes.Count(shape => shape == choice.shape) != 1)
                    {
                        messages.Add($"{label}の履帯の対象とシェイプを選び直してください。");
                        continue;
                    }

                    var plan = YakimaTankTrackClipAssets.Plan(settings, recipe, side, root);
                    if (!plan.Succeeded)
                    {
                        messages.AddRange(plan.Diagnostics.Select(item => item.Message));
                        continue;
                    }

                    var output = plan.Output(side);
                    if (output.Write == YakimaTankTrackClipWrite.Overwrite && confirmOverwrite == null)
                    {
                        messages.Add($"{label}の履帯の正規クリップがすでにあります。履帯欄から明示的に作成・再生成できます。");
                        continue;
                    }

                    selected.Add(side, new YakimaTankTrackClipChoice { target = choice.target, shape = choice.shape });
                    if (confirmOverwrite != null)
                    {
                        float cycle = request.CycleMeters(side);
                        before.Add((output, clip, cycle, candidate.BindingPath, candidate.Renderer.sharedMesh));
                        string previous = clip == null ? "未設定" : AssetDatabase.GetAssetPath(clip);
                        string action = output.Write == YakimaTankTrackClipWrite.Overwrite ? "上書き（手編集したキーは置き換わります）" : "新規作成";
                        descriptions.Add($"{label} {candidate.BindingPath} / {choice.shape} / {cycle} m\n" +
                            $"{action} {output.Path}\n現在の割当 {previous} → {output.Path}");
                    }
                }

                if (selected.Count == 0 || (confirmOverwrite != null &&
                    (messages.Count > 0 || !confirmOverwrite(string.Join("\n\n", descriptions)))))
                {
                    return messages;
                }

                if (confirmOverwrite != null)
                {
                    var current = YakimaTankTrackClipApplyRequest.For(settings);
                    var targets = Candidates(settings.modelPrefab);
                    if (settings.modelPrefab != model || EditorApplication.isPlayingOrWillChangePlaymode ||
                        before.Any(item => !StillMatches(settings, recipe, root, item.output, item.clip,
                            item.cycle, current.CycleMeters(item.output.Side)) ||
                            !TargetStillMatches(targets, selected[item.output.Side], item.path, item.mesh)))
                    {
                        messages.Add("確認後に履帯の設定または出力先が変わりました。最新の内容を確認してから実行してください。");
                        return messages;
                    }
                }

                var result = ApplyChoices(settings, recipe, selected, root);
                messages.AddRange(result.Diagnostics.Select(item => item.Message));
                if (!string.IsNullOrEmpty(result.Error))
                {
                    messages.Add("Error 履帯クリップ：" + result.Error);
                }
                if (result.Succeeded)
                {
                    messages.Add("履帯クリップを設定に適用しました。 " +
                        string.Join(" / ", result.Outputs.Select(output => output.Path)));
                }

                return messages;
            }
            catch (Exception exception)
            {
                messages.Add("Error 履帯クリップ：" + exception.Message);
                return messages;
            }
            finally
            {
                if (temporary)
                {
                    Object.DestroyImmediate(recipe);
                }
            }
        }

        private static bool StillMatches(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackClipRecipe recipe, string root,
            YakimaTankTrackClipOutput expected, AnimationClip assigned, float cycle, float currentCycle)
        {
            var plan = YakimaTankTrackClipAssets.Plan(settings, recipe, expected.Side, root);
            var current = plan.Output(expected.Side);
            return plan.Succeeded && current != null && expected.Path == current.Path &&
                expected.Write == current.Write && expected.Clip == current.Clip &&
                assigned == YakimaTankTrackClipGenerator.Clip(settings, expected.Side) && cycle.Equals(currentCycle);
        }

        private static bool TargetStillMatches(IReadOnlyList<YakimaTankTrackTargetCandidate> candidates,
            YakimaTankTrackClipChoice choice, string path, Mesh mesh)
        {
            return candidates.Any(candidate => candidate.Renderer == choice.target && candidate.BindingPath == path &&
                candidate.Renderer.sharedMesh == mesh && candidate.Shapes.Count(shape => shape == choice.shape) == 1);
        }

        private static YakimaTankTrackClipSaveResult ApplyChoices(YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipRecipe recipe, Dictionary<Sides, YakimaTankTrackClipChoice> choices, string root)
        {
            var oldLeftTarget = settings.leftTrackTarget;
            var oldRightTarget = settings.rightTrackTarget;
            var oldLeftInput = recipe.left;
            var oldRightInput = recipe.right;
            var request = YakimaTankTrackClipApplyRequest.For(settings);
            bool applied = false;
            // Apply snapshots the existing files. Restore the staged in-memory fields here if it fails.
            try
            {
                foreach (var entry in choices)
                {
                    var input = new YakimaTankTrackClipSideRecipe
                    {
                        output = recipe.Side(entry.Key).output,
                        shapes = new List<string> { entry.Value.shape },
                        poses = new List<YakimaTankTrackClipPose>
                        {
                            new YakimaTankTrackClipPose { weights = new List<float> { 0f } }
                        },
                        useEndPose = true,
                        endPose = new YakimaTankTrackClipPose
                        {
                            weights = new List<float> { YakimaTankTrackClipGenerator.MaxWeight }
                        }
                    };
                    request.TargetsBeforeApply.Add(entry.Key, YakimaTankTrackClipGenerator.Target(settings, entry.Key));
                    if (entry.Key == Sides.Left)
                    {
                        settings.leftTrackTarget = entry.Value.target;
                        recipe.left = input;
                    }
                    else
                    {
                        settings.rightTrackTarget = entry.Value.target;
                        recipe.right = input;
                    }

                    request.Generate |= entry.Key;
                }

                YakimaTankTrackClipGenerator.Confirm(settings, recipe, request.Generate);
                var result = YakimaTankTrackClipAssets.Apply(settings, recipe, request, root);
                applied = result.Succeeded;
                return result;
            }
            finally
            {
                if (!applied)
                {
                    settings.leftTrackTarget = oldLeftTarget;
                    settings.rightTrackTarget = oldRightTarget;
                    recipe.left = oldLeftInput;
                    recipe.right = oldRightInput;
                }
            }
        }
    }
}
