using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>正規の出力への書き方。</summary>
    public enum YakimaTankTrackClipWrite
    {
        /// <summary>正規のパスが空いているので、新しく作る。</summary>
        Create,

        /// <summary>レシピが記録した正規の出力の中身を、全部置き換える（GUID と local file ID を保つ）。</summary>
        Overwrite
    }

    /// <summary>片側の正規の出力。</summary>
    public sealed class YakimaTankTrackClipOutput
    {
        public YakimaTankTrackSides Side;
        public string Path;
        public YakimaTankTrackClipWrite Write;

        /// <summary>上書きする今のクリップ（新しく作るなら null）。保存に成功した後は、保存して読み直したクリップ。</summary>
        public AnimationClip Clip;
    }

    /// <summary>書く前の、正規の出力先と所有の確認の結果。診断が 1 つでもあれば、Outputs は空。</summary>
    public sealed class YakimaTankTrackClipOutputPlan
    {
        public string RecipePath;
        public readonly List<YakimaTankTrackClipOutput> Outputs = new List<YakimaTankTrackClipOutput>();
        public readonly List<YakimaTankTrackClipDiagnostic> Diagnostics = new List<YakimaTankTrackClipDiagnostic>();

        public bool Succeeded => Diagnostics.Count == 0;

        public YakimaTankTrackClipOutput Output(YakimaTankTrackSides side)
        {
            return Outputs.FirstOrDefault(output => output.Side == side);
        }
    }

    /// <summary>保存（<see cref="YakimaTankTrackClipAssets.Save"/>）と、設定への適用（<see cref="YakimaTankTrackClipAssets.Apply"/>）の結果。</summary>
    public sealed class YakimaTankTrackClipSaveResult
    {
        public bool Succeeded;

        /// <summary>書く前に止めた理由。このときは何も書いていない。</summary>
        public readonly List<YakimaTankTrackClipDiagnostic> Diagnostics = new List<YakimaTankTrackClipDiagnostic>();

        /// <summary>書いている途中で失敗した理由。書いたものは元に戻した（戻せなかったものがあれば、その旨も書く）。</summary>
        public string Error;

        /// <summary>保存した側の出力。失敗したときと、外すだけの適用では空。</summary>
        public readonly List<YakimaTankTrackClipOutput> Outputs = new List<YakimaTankTrackClipOutput>();

        /// <summary>
        /// 保存したレシピ。保存していない新しいレシピを渡したときは、その写しを正規の場所に保存したもので、渡したレシピは保存しない。以後はこちらを使う。
        /// 外すだけの適用ではレシピに触れないので、渡したレシピのまま。
        /// </summary>
        public YakimaTankTrackClipRecipe Recipe;

        public YakimaTankTrackClipOutput Output(YakimaTankTrackSides side)
        {
            return Outputs.FirstOrDefault(output => output.Side == side);
        }
    }

    /// <summary>
    /// 設定への適用（<see cref="YakimaTankTrackClipAssets.Apply"/>）で頼むこと。作る側（<see cref="Generate"/>）と、クリップの参照を明示的に外す側（<see cref="Clear"/>）。
    /// どちらでもない側は、入力を省いたものとして、今のクリップ・周期・対象をそのまま残す（SPEC §1.5「生成しない側の入力省略」）。
    /// </summary>
    public sealed class YakimaTankTrackClipApplyRequest
    {
        /// <summary>作って、正規の出力の参照と、確かめた周期を設定に書く側。</summary>
        public YakimaTankTrackSides Generate;

        /// <summary>設定のクリップの参照を空にする側。周期と対象は残し、.anim とレシピには触れない（正規の出力も利用者のコピーも消さない）。</summary>
        public YakimaTankTrackSides Clear;

        // カーブを組む間だけ新しい対象で検証する。設定を退避して Writer に渡す前に、元の対象に戻せるようにする。
        internal readonly Dictionary<YakimaTankTrackSides, SkinnedMeshRenderer> TargetsBeforeApply =
            new Dictionary<YakimaTankTrackSides, SkinnedMeshRenderer>();

        /// <summary>左を作るときの、確かめた周期（m）。作らない側では使わない。</summary>
        public float LeftCycleMeters;

        /// <summary>右を作るときの、確かめた周期（m）。作らない側では使わない。</summary>
        public float RightCycleMeters;

        /// <summary>今の設定の周期を初めの値にした頼み。画面は、この値を見せて確かめさせてから渡す。</summary>
        public static YakimaTankTrackClipApplyRequest For(YakimaTankSetupSettingsV0_8 settings)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            return new YakimaTankTrackClipApplyRequest { LeftCycleMeters = settings.leftTrackCycleMeters, RightCycleMeters = settings.rightTrackCycleMeters };
        }

        public float CycleMeters(YakimaTankTrackSides side)
        {
            switch (side)
            {
                case YakimaTankTrackSides.Left:
                    return LeftCycleMeters;
                case YakimaTankTrackSides.Right:
                    return RightCycleMeters;
                default:
                    throw new ArgumentException("左か右の 1 つを指定してください: " + side, nameof(side));
            }
        }
    }

    /// <summary>
    /// 履帯のクリップ（#17）の正規の出力の保存と、設定への適用。正規の出力は、設定の GUID のフォルダの Track_L.anim・Track_R.anim と、レシピ（Editor/TrackRecipe.asset）。
    /// レシピが記録した出力だけを上書きし、所有を確かめられなければ何も書かずに止める。今回作る側のクリップとレシピ（適用では設定も）のほかには触れない。
    /// 途中で失敗すれば、上書きしたファイルを元のバイトに戻し、今回作ったアセットとフォルダだけを消す。設定に書くのは適用（Writer 経由）だけ。
    /// </summary>
    public static class YakimaTankTrackClipAssets
    {
        /// <summary>テストで、書く直前に失敗させるための口（書くアセットのパスを受け取る。適用では設定のパスも）。</summary>
        internal static Action<string> BeforeWriteForTests;

        /// <summary>テストで、書いた後・読み直しの前に、ファイルを変えるか失敗させるための口（適用では設定のパスも）。</summary>
        internal static Action<string> AfterWriteForTests;

        /// <summary>テストで、Writer に渡す前の頼みを変えるための口（Writer が断る頼みにする）。</summary>
        internal static Action<SettingsRequest> BeforeSettingsWriteForTests;

        public static string ClipPathFor(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackSides side, string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            string folder = YakimaTankTrackClipRecipe.FolderFor(settings, root);
            return folder == null ? null : folder + "/" + YakimaTankTrackClipGenerator.ClipName(side) + ".anim";
        }

        /// <summary>
        /// 選んだ側の正規の出力先と、新しく作るか上書きするかを決める（何も書かない）。上書きしてよいのは、正規のパスにあるクリップが、
        /// 正規の場所のレシピが出力として記録したものと同じとき。レシピがない・移された、記録した出力が移された、記録にないアセットがあるときは止める。
        /// </summary>
        public static YakimaTankTrackClipOutputPlan Plan(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipRecipe recipe,
            YakimaTankTrackSides sides,
            string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (recipe == null)
            {
                throw new ArgumentNullException(nameof(recipe));
            }

            var plan = new YakimaTankTrackClipOutputPlan();
            void Add(YakimaTankTrackSides at, YakimaTankTrackClipProblem problem, string message) =>
                plan.Diagnostics.Add(new YakimaTankTrackClipDiagnostic { Sides = at, Problem = problem, Message = message });

            sides &= YakimaTankTrackSides.Both;
            string label = YakimaTankTrackClipGenerator.Label(sides);
            if (sides == YakimaTankTrackSides.None)
            {
                Add(sides, YakimaTankTrackClipProblem.NoSide, "作る側（左・右・両側）を選んでください。");
                return plan;
            }

            if (recipe.settings != settings)
            {
                Add(sides, YakimaTankTrackClipProblem.NotOwner, YakimaTankTrackClipGenerator.NotOwnerMessage(recipe, sides));
                return plan;
            }

            plan.RecipePath = YakimaTankTrackClipRecipe.PathFor(settings, root);
            if (plan.RecipePath == null)
            {
                Add(sides, YakimaTankTrackClipProblem.SettingsNotSaved, $"{label}：設定「{settings.name}」がアセットとして保存されていないので、出力先が決まりません。設定を保存してから作ってください。");
                return plan;
            }

            bool newRecipe = !EditorUtility.IsPersistent(recipe);
            string recipeAt = AssetDatabase.GetAssetPath(recipe);
            if (!newRecipe && recipeAt != plan.RecipePath)
            {
                Add(sides, YakimaTankTrackClipProblem.OwnershipUnknown,
                    $"{label}：レシピが正規の場所 {plan.RecipePath} になく、{recipeAt} にあります。出力を作ったレシピか確かめられないので、何も書きません。レシピを {plan.RecipePath} に戻してください。");
                return plan;
            }

            if (newRecipe && Exists(plan.RecipePath))
            {
                Object found = AssetDatabase.LoadMainAssetAtPath(plan.RecipePath);
                if (found is YakimaTankTrackClipRecipe)
                {
                    Add(sides, YakimaTankTrackClipProblem.OwnershipUnknown,
                        $"{label}：{plan.RecipePath} に、この設定のレシピがすでにあります。新しいレシピでは前の出力を確かめられないので、何も書きません。そのレシピを読み込んで作り直してください。");
                }
                else
                {
                    Add(sides, YakimaTankTrackClipProblem.OutputOccupied,
                        $"{label}：レシピの置き場所 {plan.RecipePath} に、レシピでないアセット{Named(found)}があります。何も書きません。残すなら、Project で別の名前に変えるか別のフォルダへ移してから作り直してください。");
                }

                return plan;
            }

            foreach (YakimaTankTrackSides side in YakimaTankTrackClipGenerator.Each(sides))
            {
                YakimaTankTrackClipOutput output = PlanSide(settings, recipe, side, root, newRecipe, plan.RecipePath, Add);
                if (output != null)
                {
                    plan.Outputs.Add(output);
                }
            }

            if (!plan.Succeeded)
            {
                plan.Outputs.Clear();
            }

            return plan;
        }

        /// <summary>
        /// 組み立てたクリップ（<see cref="YakimaTankTrackClipGenerator.Build"/> の結果）を正規の出力に保存し、所有の記録とレシピの入力を保存する。
        /// 書く前に、所有（<see cref="Plan"/>）と書き込み先（<see cref="YakimaTankTrackClipGenerator.CheckClips"/>）を確かめ、誤りがあれば何も書かない。
        /// 既存の正規の出力は、組み立てたクリップで中身を全部置き換え、保存したクリップは読み直して組み立てたものと突き合わせる。
        /// レシピの保存まで済めば成功。途中で失敗すれば、書いたものを元に戻す。組み立ての結果は写し元として読むだけで変えないので、
        /// 失敗しても同じ結果で保存し直せる。使い終えたら Dispose する。
        /// </summary>
        public static YakimaTankTrackClipSaveResult Save(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipRecipe recipe,
            YakimaTankTrackClipBuild build,
            string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (recipe == null)
            {
                throw new ArgumentNullException(nameof(recipe));
            }

            if (build == null)
            {
                throw new ArgumentNullException(nameof(build));
            }

            var result = new YakimaTankTrackClipSaveResult();
            if (RejectUnsupported(settings, YakimaTankTrackSides.Both, result))
            {
                return result;
            }

            Store(settings, recipe, build, root, result, null);
            return result;
        }

        private static bool RejectUnsupported(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackSides sides,
            YakimaTankTrackClipSaveResult result)
        {
            string unsupported = YakimaTankSetupValidator.UnsupportedSettingsProblem(settings);
            if (unsupported == null)
            {
                return false;
            }

            result.Diagnostics.Add(new YakimaTankTrackClipDiagnostic
            {
                Sides = sides,
                Problem = YakimaTankTrackClipProblem.UnsupportedSettings,
                Message = unsupported
            });
            return true;
        }

        /// <summary>
        /// 選んだ側のクリップを組み立てて正規の出力に保存し、その参照と確かめた周期を Writer で設定に書き（外す側は参照を空にする）、
        /// 設定を読み直して確かめてから、レシピの入力と所有の記録を保存する（SPEC §1.5 手順4）。ここまでを 1 つの操作にする。
        /// 書く前の検証（周期・組み立て・所有・書き込み先）で誤りがあれば、何も書かずに診断を返す。
        /// 保存・Writer・読み直し・レシピの保存のどれかで失敗すれば、クリップ・設定・レシピを元のバイトとメモリに戻し、今回作ったアセットとフォルダだけを消す。
        /// 作る側でも外す側でもない側のクリップ・周期・対象には触れない。外すだけなら、クリップとレシピには触れない（recipe は null でよい）。
        /// </summary>
        public static YakimaTankTrackClipSaveResult Apply(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipRecipe recipe,
            YakimaTankTrackClipApplyRequest request,
            string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            YakimaTankTrackSides generate = request.Generate & YakimaTankTrackSides.Both;
            YakimaTankTrackSides clear = request.Clear & YakimaTankTrackSides.Both;
            if ((generate & clear) != YakimaTankTrackSides.None)
            {
                throw new ArgumentException("同じ側を作りながら外すことはできません: " + (generate & clear), nameof(request));
            }

            if (generate != YakimaTankTrackSides.None && recipe == null)
            {
                throw new ArgumentNullException(nameof(recipe));
            }

            var result = new YakimaTankTrackClipSaveResult();
            void Add(YakimaTankTrackSides at, YakimaTankTrackClipProblem problem, string message) =>
                result.Diagnostics.Add(new YakimaTankTrackClipDiagnostic { Sides = at, Problem = problem, Message = message });

            YakimaTankTrackSides sides = generate | clear;
            // 型と設定版は、クリップ・レシピ・設定のどれを書くより先に確かめる（RF-01）。
            if (RejectUnsupported(settings, sides, result))
            {
                return result;
            }

            if (sides == YakimaTankTrackSides.None)
            {
                Add(sides, YakimaTankTrackClipProblem.NoSide, "作る側か外す側（左・右）を選んでください。");
                return result;
            }

            string settingsPath = AssetDatabase.GetAssetPath(settings);
            if (string.IsNullOrEmpty(settingsPath))
            {
                Add(sides, YakimaTankTrackClipProblem.SettingsNotSaved,
                    $"{YakimaTankTrackClipGenerator.Label(sides)}：設定「{settings.name}」がアセットとして保存されていないので、適用できません。設定を保存してから適用してください。");
                return result;
            }

            foreach (YakimaTankTrackSides side in YakimaTankTrackClipGenerator.Each(generate))
            {
                float cycle = request.CycleMeters(side);
                if (!YakimaTankSetupValidator.IsFinite(cycle) || cycle <= 0f)
                {
                    string label = YakimaTankTrackClipGenerator.Label(side);
                    Add(side, YakimaTankTrackClipProblem.InvalidCycle,
                        $"{label}の周期 {cycle} m は使えません。0 より大きい数（m）にしてください。周期は、{label}の履帯が同じ模様に戻るまでに進む距離です。");
                }
            }

            if (generate == YakimaTankTrackSides.None)
            {
                // 外すだけ。クリップとレシピは書かないので、戻すのは設定だけ。
                var undo = new Rollback();
                try
                {
                    WriteSettings(settings, settingsPath, request, clear, new YakimaTankTrackClipOutput[0], undo);
                    result.Recipe = recipe;
                    result.Succeeded = true;
                }
                catch (Exception exception)
                {
                    Fail(result, exception, undo, null);
                }

                return result;
            }

            // 周期の誤りがあっても組み立てまで確かめる。画面が、直す所を一度に示せるようにするため。
            using (YakimaTankTrackClipBuild build = YakimaTankTrackClipGenerator.Build(settings, recipe, generate, clear))
            {
                result.Diagnostics.AddRange(build.Diagnostics);
                if (result.Diagnostics.Count == 0)
                {
                    Store(settings, recipe, build, root, result, (plan, undo) => WriteSettings(settings, settingsPath, request, clear, plan.Outputs, undo));
                }
            }

            return result;
        }

        /// <summary>
        /// 所有と書き込み先を確かめてから書く。beforeRecipe は、クリップを保存して読み直した後・レシピを保存する前に、同じ戻しの中で呼ぶ（適用の設定の書き込み）。
        /// </summary>
        private static void Store(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipRecipe recipe,
            YakimaTankTrackClipBuild build,
            string root,
            YakimaTankTrackClipSaveResult result,
            Action<YakimaTankTrackClipOutputPlan, Rollback> beforeRecipe)
        {
            if (!build.Succeeded)
            {
                result.Diagnostics.AddRange(build.Diagnostics);
                return;
            }

            YakimaTankTrackSides sides = build.Plans.Aggregate(YakimaTankTrackSides.None, (all, made) => all | made.Side);
            YakimaTankTrackClipOutputPlan plan = Plan(settings, recipe, sides, root);
            result.Diagnostics.AddRange(plan.Diagnostics);
            if (result.Diagnostics.Count == 0)
            {
                // 確かめた後に、モデル・対象・反対側のクリップ・組み立てたクリップが変わりうるので、書く直前にもう一度突き合わせる。
                result.Diagnostics.AddRange(YakimaTankTrackClipGenerator.CheckClips(settings, build));
            }

            if (result.Diagnostics.Count > 0)
            {
                return;
            }

            Write(recipe, build, plan, result, beforeRecipe);
        }

        private static YakimaTankTrackClipOutput PlanSide(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankTrackClipRecipe recipe,
            YakimaTankTrackSides side,
            string root,
            bool newRecipe,
            string recipePath,
            Action<YakimaTankTrackSides, YakimaTankTrackClipProblem, string> add)
        {
            string label = YakimaTankTrackClipGenerator.Label(side);
            string path = ClipPathFor(settings, side, root);
            var output = new YakimaTankTrackClipOutput { Side = side, Path = path, Write = YakimaTankTrackClipWrite.Create };
            const string keep = "何も書きません。残すなら、Project で別の名前に変えるか別のフォルダへ移してから作り直してください。";
            YakimaTankAssetIdentity recorded = recipe.Side(side).output;
            bool occupied = Exists(path);
            Object found = occupied ? AssetDatabase.LoadMainAssetAtPath(path) : null;
            if (recorded == null || string.IsNullOrEmpty(recorded.guid))
            {
                if (!occupied)
                {
                    return output;
                }

                if (newRecipe)
                {
                    add(side, YakimaTankTrackClipProblem.OwnershipUnknown,
                        $"{label}：出力先 {path} にアセット{Named(found)}がありますが、この設定のレシピ（{recipePath}）がないので、この設定が作った出力か確かめられません。{keep}");
                }
                else
                {
                    add(side, YakimaTankTrackClipProblem.OutputOccupied, $"{label}：出力先 {path} に、レシピが出力として記録していないアセット{Named(found)}があります。{keep}");
                }

                return null;
            }

            string recordedPath = AssetDatabase.GUIDToAssetPath(recorded.guid);
            bool recordedExists = !string.IsNullOrEmpty(recordedPath) && Exists(recordedPath);
            if (occupied)
            {
                if (found is AnimationClip clip && YakimaTankAssetIdentity.Of(clip).SameAs(recorded))
                {
                    output.Write = YakimaTankTrackClipWrite.Overwrite;
                    output.Clip = clip;
                    return output;
                }

                string elsewhere = recordedExists && recordedPath != path ? $"記録した出力は {recordedPath} にあります。" : string.Empty;
                add(side, YakimaTankTrackClipProblem.OutputOccupied,
                    $"{label}：出力先 {path} のアセット{Named(found)}は、レシピが出力として記録したもの（{recorded.name}）ではありません。{elsewhere}{keep}");
                return null;
            }

            if (recordedExists)
            {
                add(side, YakimaTankTrackClipProblem.OwnershipUnknown,
                    $"{label}：レシピが記録した出力が、{path} から {recordedPath} に移されています。正規の出力か確かめられないので、何も書きません。{path} に戻してから作り直してください。");
                return null;
            }

            // 記録した出力が消えていれば、空いた正規のパスに新しく作り、記録を付け替える。止めると、レシピを消すほかに作り直す方法がなくなる。
            // 消えたクリップの GUID を保つとは約束できない（同じ Editor の中では、Unity が同じパスに同じ GUID を振り直すことがある）。
            return output;
        }

        private static void Write(
            YakimaTankTrackClipRecipe recipe,
            YakimaTankTrackClipBuild build,
            YakimaTankTrackClipOutputPlan plan,
            YakimaTankTrackClipSaveResult result,
            Action<YakimaTankTrackClipOutputPlan, Rollback> beforeRecipe)
        {
            var undo = new Rollback();
            bool newRecipe = !EditorUtility.IsPersistent(recipe);
            YakimaTankTrackClipRecipe stored = null;
            try
            {
                if (!newRecipe)
                {
                    undo.KeepRecipe(recipe, plan.RecipePath);
                }

                foreach (YakimaTankTrackClipOutput output in plan.Outputs)
                {
                    undo.Folders.AddRange(EnsureFolder(Path.GetDirectoryName(output.Path)?.Replace('\\', '/')));
                    AnimationClip made = build.Clip(output.Side);
                    string expected = Describe(made);
                    YakimaTankAssetIdentity before = output.Write == YakimaTankTrackClipWrite.Overwrite ? YakimaTankAssetIdentity.Of(output.Clip) : null;
                    BeforeWriteForTests?.Invoke(output.Path);
                    if (output.Write == YakimaTankTrackClipWrite.Create)
                    {
                        // 組み立てたクリップそのものをアセットにしない。失敗して消すと呼び出し元の組み立ての結果まで壊れ、同じ結果で保存し直せなくなる。
                        var copy = new AnimationClip();
                        EditorUtility.CopySerialized(made, copy);
                        undo.Created.Add(output.Path);
                        undo.Copies.Add(copy);
                        AssetDatabase.CreateAsset(copy, output.Path);
                    }
                    else
                    {
                        undo.KeepClip(output.Path);

                        // 既存のファイルを消して作り直さない。GUID が変わり、設定やシーンからの参照が切れる（SPEC §1.3）。
                        EditorUtility.CopySerialized(made, output.Clip);
                        EditorUtility.SetDirty(output.Clip);
                        AssetDatabase.SaveAssetIfDirty(output.Clip);
                    }

                    AfterWriteForTests?.Invoke(output.Path);
                    output.Clip = ReloadAndCheck(output, expected, before);
                }

                // レシピは最後に保存する。レシピの入力と所有の記録の保存まで済んで成功とするため（SPEC §1.5 手順4）。
                beforeRecipe?.Invoke(plan, undo);

                // 渡された新しいレシピそのものは保存しない。失敗して消すと、画面が持っている入力ごと消えるため。
                stored = newRecipe ? Object.Instantiate(recipe) : recipe;
                stored.name = Path.GetFileNameWithoutExtension(YakimaTankTrackClipRecipe.RecipeFileName);
                undo.RecipeTouched = true;
                foreach (YakimaTankTrackClipOutput output in plan.Outputs)
                {
                    stored.Side(output.Side).output = YakimaTankAssetIdentity.Of(output.Clip);
                }

                BeforeWriteForTests?.Invoke(plan.RecipePath);
                if (newRecipe)
                {
                    undo.Folders.AddRange(EnsureFolder(Path.GetDirectoryName(plan.RecipePath)?.Replace('\\', '/')));
                    undo.Created.Add(plan.RecipePath);
                    AssetDatabase.CreateAsset(stored, plan.RecipePath);
                }
                else
                {
                    EditorUtility.SetDirty(stored);
                }

                AssetDatabase.SaveAssetIfDirty(stored);
                AfterWriteForTests?.Invoke(plan.RecipePath);
                Require(EditorUtility.IsPersistent(stored) && AssetDatabase.GetAssetPath(stored) == plan.RecipePath && !EditorUtility.IsDirty(stored),
                    "レシピを保存できませんでした: " + plan.RecipePath);
                result.Outputs.AddRange(plan.Outputs);
                result.Recipe = stored;
                result.Succeeded = true;
            }
            catch (Exception exception)
            {
                Fail(result, exception, undo, newRecipe ? stored : null);
            }
        }

        private static void Fail(YakimaTankTrackClipSaveResult result, Exception exception, Rollback undo, YakimaTankTrackClipRecipe transientRecipe)
        {
            result.Error = exception.Message;
            string failures = undo.Run(transientRecipe);
            if (failures != null)
            {
                result.Error += " 元に戻せなかったもの: " + failures;
            }
        }

        /// <summary>
        /// 作った側の正規の出力の参照と周期、外す側の空の参照を、Writer で一度に設定へ書き、設定を読み直して確かめる。
        /// どちらでもない側は、書く前のメモリの値（クリップ・周期）のままであることも確かめる。書く前に、設定のファイルとメモリを戻しに控える。
        /// </summary>
        private static void WriteSettings(
            YakimaTankSetupSettingsV0_8 settings,
            string settingsPath,
            YakimaTankTrackClipApplyRequest request,
            YakimaTankTrackSides clear,
            IReadOnlyList<YakimaTankTrackClipOutput> outputs,
            Rollback undo)
        {
            var expected = YakimaTankTrackClipGenerator.Each(YakimaTankTrackSides.Both)
                .ToDictionary(side => side, side => (clip: YakimaTankTrackClipGenerator.Clip(settings, side),
                    cycle: Cycle(settings, side), target: YakimaTankTrackClipGenerator.Target(settings, side)));

            // 参照と周期は Writer だけが書く。モデルの対応や型の確かめ方を、ここで別に持たない（TASKS E5）。
            // Undo で設定だけを戻すと、上書き済みのクリップと対象が食い違う。素材と組で確定する経路では設定だけの Undo を登録しない。
            var write = new SettingsRequest { RecordUndo = request.TargetsBeforeApply.Count == 0 };
            foreach (YakimaTankTrackClipOutput output in outputs)
            {
                float cycle = request.CycleMeters(output.Side);
                write.Assets[ClipField(output.Side)] = new SettingsAssetReference { Path = output.Path, LocalFileId = YakimaTankAssetIdentity.Of(output.Clip).localId };
                write.Values[CycleField(output.Side)] = cycle;
                var target = expected[output.Side].target;
                if (request.TargetsBeforeApply.ContainsKey(output.Side))
                {
                    string field = output.Side == YakimaTankTrackSides.Left
                        ? nameof(YakimaTankSetupSettingsV0_8.leftTrackTarget) : nameof(YakimaTankSetupSettingsV0_8.rightTrackTarget);
                    write.ModelReferences[field] = YakimaTankModelPaths.GetPath(target.transform, settings.modelPrefab.transform);
                }
                expected[output.Side] = (output.Clip, cycle, target);
            }

            foreach (YakimaTankTrackSides side in YakimaTankTrackClipGenerator.Each(clear))
            {
                write.Assets[ClipField(side)] = null;
                expected[side] = (null, expected[side].cycle, expected[side].target);
            }

            foreach (var entry in request.TargetsBeforeApply)
            {
                if (entry.Key == YakimaTankTrackSides.Left)
                {
                    settings.leftTrackTarget = entry.Value;
                }
                else
                {
                    settings.rightTrackTarget = entry.Value;
                }
            }

            undo.KeepSettings(settings, settingsPath);
            BeforeSettingsWriteForTests?.Invoke(write);
            BeforeWriteForTests?.Invoke(settingsPath);
            SettingsWriteResult written = YakimaTankSettingsWriter.Write(settingsPath, write);
            Require(written.Succeeded, $"設定 {settingsPath} に書けませんでした（{string.Join(" ", written.Errors)}）。");
            AfterWriteForTests?.Invoke(settingsPath);
            CheckSettings(settings, settingsPath, expected);
        }

        /// <summary>
        /// 設定のファイルを、メモリの設定とは別に読み直して、両側のクリップの参照と周期が頼んだとおりかを確かめる。メモリの設定も同じに確かめる。
        /// メモリの設定を捨てて読み直さない。画面と呼び出し元が同じ設定を持っていて、捨てると、その参照が使えなくなるため。
        /// AssetDatabase.LoadAssetAtPath は読み込み済みのメモリの設定を返し、ファイルを読まないので、内部の API の
        /// InternalEditorUtility.LoadSerializedFileAndForget で別に読む。Unity の版を上げるときは、この API が残っているかを確かめる。
        /// </summary>
        private static void CheckSettings(
            YakimaTankSetupSettingsV0_8 settings,
            string settingsPath,
            Dictionary<YakimaTankTrackSides, (AnimationClip clip, float cycle, SkinnedMeshRenderer target)> expected)
        {
            Object[] loaded = InternalEditorUtility.LoadSerializedFileAndForget(settingsPath);
            try
            {
                YakimaTankSetupSettingsV0_8 stored = loaded.OfType<YakimaTankSetupSettingsV0_8>().FirstOrDefault();
                Require(stored != null, $"保存した設定を {settingsPath} から読み直せません。");
                foreach (KeyValuePair<YakimaTankTrackSides, (AnimationClip clip, float cycle, SkinnedMeshRenderer target)> want in expected)
                {
                    CheckSide($"保存して読み直した設定（{settingsPath}）", stored, want.Key, want.Value);
                    CheckSide("メモリの設定", settings, want.Key, want.Value);
                }
            }
            finally
            {
                foreach (Object copy in loaded.Where(copy => copy != null && !EditorUtility.IsPersistent(copy)))
                {
                    Object.DestroyImmediate(copy);
                }
            }
        }

        private static void CheckSide(string what, YakimaTankSetupSettingsV0_8 actual, YakimaTankTrackSides side, (AnimationClip clip, float cycle, SkinnedMeshRenderer target) want)
        {
            string label = YakimaTankTrackClipGenerator.Label(side);
            AnimationClip clip = YakimaTankTrackClipGenerator.Clip(actual, side);
            Require(SameAsset(clip, want.clip), $"{label}：{what}の {ClipField(side)} が {ClipName(clip)} で、頼んだ {ClipName(want.clip)} と違います。");

            // 書かない側の周期が NaN でも同じとみなす（== では NaN が自分と等しくない）。
            var target = YakimaTankTrackClipGenerator.Target(actual, side);
            Require(SameAsset(target, want.target), $"{label}：{what}の履帯の対象が頼んだ対象と違います。");
            float cycle = Cycle(actual, side);
            Require(cycle.Equals(want.cycle), $"{label}：{what}の {CycleField(side)} が {cycle} で、頼んだ {want.cycle} と違います。");
        }

        private static bool SameAsset(Object actual, Object expected)
        {
            if (actual == null || expected == null)
            {
                return actual == null && expected == null;
            }

            YakimaTankAssetIdentity identity = YakimaTankAssetIdentity.Of(actual);
            return actual == expected || (!string.IsNullOrEmpty(identity.guid) && identity.SameAs(YakimaTankAssetIdentity.Of(expected)));
        }

        private static string ClipName(AnimationClip clip)
        {
            return clip == null ? "（なし）" : $"「{clip.name}」";
        }

        private static float Cycle(YakimaTankSetupSettingsV0_8 settings, YakimaTankTrackSides side)
        {
            return side == YakimaTankTrackSides.Left ? settings.leftTrackCycleMeters : settings.rightTrackCycleMeters;
        }

        private static string ClipField(YakimaTankTrackSides side)
        {
            return side == YakimaTankTrackSides.Left ? nameof(YakimaTankSetupSettingsV0_8.leftTrackClip) : nameof(YakimaTankSetupSettingsV0_8.rightTrackClip);
        }

        private static string CycleField(YakimaTankTrackSides side)
        {
            return side == YakimaTankTrackSides.Left ? nameof(YakimaTankSetupSettingsV0_8.leftTrackCycleMeters) : nameof(YakimaTankSetupSettingsV0_8.rightTrackCycleMeters);
        }

        private static AnimationClip ReloadAndCheck(YakimaTankTrackClipOutput output, string expected, YakimaTankAssetIdentity before)
        {
            string label = YakimaTankTrackClipGenerator.Label(output.Side);
            AnimationClip saved = Reload(output.Path);
            Require(saved != null && AssetDatabase.LoadMainAssetAtPath(output.Path) == saved, $"{label}：保存したクリップを {output.Path} から読み直せません。");
            Require(before == null || YakimaTankAssetIdentity.Of(saved).SameAs(before), $"{label}：上書きした {output.Path} の GUID か local file ID が変わりました。");
            string actual = Describe(saved);
            Require(actual == expected, $"{label}：保存して読み直した {output.Path} が、組み立てたクリップと違います（{FirstDifference(expected, actual)}）。");
            return saved;
        }

        /// <summary>メモリのクリップを捨ててから、ファイルを読み直す。読み込み済みのクリップを見るだけでは、ファイルに書けたかが分からない。</summary>
        private static AnimationClip Reload(string path)
        {
            var loaded = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (loaded != null)
            {
                Resources.UnloadAsset(loaded);
            }

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        }

        /// <summary>突き合わせに使う、クリップの中身の写し（設定・イベントと参照のカーブの数・全カーブの全キー）。</summary>
        private static string Describe(AnimationClip clip)
        {
            AnimationClipSettings clipSettings = AnimationUtility.GetAnimationClipSettings(clip);
            var lines = new List<string>
            {
                $"名前 {clip.name}・長さ {clip.length:R}・{clip.frameRate:R} fps・Legacy {clip.legacy}・ループ {clipSettings.loopTime}・" +
                $"イベント {AnimationUtility.GetAnimationEvents(clip).Length} 個・参照のカーブ {AnimationUtility.GetObjectReferenceCurveBindings(clip).Length} 本"
            };
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip).OrderBy(YakimaTankTrackClipGenerator.Key, StringComparer.Ordinal))
            {
                AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
                lines.Add(YakimaTankTrackClipGenerator.DescribeBinding(binding) + "：" + string.Join(" ", curve.keys.Select((key, i) =>
                    $"({key.time:R}, {key.value:R}, {key.inTangent:R}, {key.outTangent:R}, {key.inWeight:R}, {key.outWeight:R}, {key.weightedMode}, " +
                    $"{AnimationUtility.GetKeyLeftTangentMode(curve, i)}, {AnimationUtility.GetKeyRightTangentMode(curve, i)})")));
            }

            return string.Join("\n", lines);
        }

        private static string FirstDifference(string expected, string actual)
        {
            string[] want = expected.Split('\n');
            string[] got = actual.Split('\n');
            for (int i = 0; i < Math.Max(want.Length, got.Length); i++)
            {
                string a = i < want.Length ? want[i] : "（なし）";
                string b = i < got.Length ? got[i] : "（なし）";
                if (a != b)
                {
                    return $"組み立てたもの「{a}」、読み直したもの「{b}」";
                }
            }

            return "違いが見つかりません";
        }

        /// <summary>フォルダを作り、今回作ったフォルダを親から順に返す。</summary>
        private static List<string> EnsureFolder(string folder)
        {
            var created = new List<string>();
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder))
            {
                return created;
            }

            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            created.AddRange(EnsureFolder(parent));
            string guid = AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
            Require(!string.IsNullOrEmpty(guid) && AssetDatabase.GUIDToAssetPath(guid) == folder, "フォルダを作れませんでした: " + folder);
            created.Add(folder);
            return created;
        }

        private static bool Exists(string path)
        {
            return File.Exists(path) || Directory.Exists(path);
        }

        private static string Named(Object asset)
        {
            return asset == null ? string.Empty : $"「{asset.name}」（{asset.GetType().Name}）";
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        /// <summary>書く前の状態の控えと、失敗したときの戻し方。</summary>
        private sealed class Rollback
        {
            /// <summary>今回作ったアセットと、親から順に作ったフォルダ。</summary>
            public readonly List<string> Created = new List<string>();

            public readonly List<string> Folders = new List<string>();

            /// <summary>新しく作る出力のために、組み立てたクリップから写したもの（アセットにならずに残ったものを捨てる）。</summary>
            public readonly List<AnimationClip> Copies = new List<AnimationClip>();

            /// <summary>レシピの所有の記録を書き換え始めた。</summary>
            public bool RecipeTouched;

            private readonly List<(string path, byte[] bytes)> _clips = new List<(string, byte[])>();
            private YakimaTankTrackClipRecipe _recipe;
            private string _recipePath;
            private byte[] _recipeBytes;
            private string _recipeJson;
            private bool _recipeWasDirty;
            private YakimaTankSetupSettingsV0_8 _settings;
            private string _settingsPath;
            private byte[] _settingsBytes;
            private string _settingsJson;
            private bool _settingsWasDirty;

            // 控えはバイトのまま戻す。読み込んだアセットから書き直すと、中身が同じでもファイルに差分が出うる。
            // メモリにだけある手の編集は控えない。成功しても上書きで消えるもので、画面が先に知らせる（SPEC §1.5 手順3）。
            public void KeepClip(string path)
            {
                _clips.Add((path, File.ReadAllBytes(path)));
            }

            /// <summary>保存済みのレシピは、ファイルと、画面がまだ保存していない入力を含むメモリの中身の両方を控える。</summary>
            public void KeepRecipe(YakimaTankTrackClipRecipe recipe, string path)
            {
                _recipe = recipe;
                _recipePath = path;
                _recipeBytes = File.ReadAllBytes(path);
                _recipeJson = EditorJsonUtility.ToJson(recipe);
                _recipeWasDirty = EditorUtility.IsDirty(recipe);
            }

            /// <summary>設定も、ファイルと、画面がまだ保存していない値を含むメモリの中身の両方を控える（Writer はメモリの値ごと保存するため）。</summary>
            public void KeepSettings(YakimaTankSetupSettingsV0_8 settings, string path)
            {
                _settings = settings;
                _settingsPath = path;
                _settingsBytes = File.ReadAllBytes(path);
                _settingsJson = EditorJsonUtility.ToJson(settings);
                _settingsWasDirty = EditorUtility.IsDirty(settings);
            }

            /// <summary>戻せなかったものがあれば、その説明を返す。</summary>
            public string Run(YakimaTankTrackClipRecipe transientRecipe)
            {
                var failures = new List<string>();
                void Try(string what, Action action)
                {
                    try
                    {
                        action();
                    }
                    catch (Exception exception)
                    {
                        failures.Add($"{what}（{exception.Message}）");
                    }
                }

                foreach ((string path, byte[] bytes) in _clips)
                {
                    Try(path, () =>
                    {
                        File.WriteAllBytes(path, bytes);
                        Reload(path);
                    });
                }

                if (RecipeTouched && _recipe != null)
                {
                    Try(_recipePath, () =>
                    {
                        File.WriteAllBytes(_recipePath, _recipeBytes);
                        AssetDatabase.ImportAsset(_recipePath, ImportAssetOptions.ForceUpdate);
                        EditorJsonUtility.FromJsonOverwrite(_recipeJson, _recipe);
                        if (_recipeWasDirty)
                        {
                            EditorUtility.SetDirty(_recipe);
                        }
                    });
                }

                // 今回作ったクリップを消す前に戻す。設定がそのクリップを指したまま消えないようにするため。
                if (_settings != null)
                {
                    Try(_settingsPath, () =>
                    {
                        File.WriteAllBytes(_settingsPath, _settingsBytes);
                        AssetDatabase.ImportAsset(_settingsPath, ImportAssetOptions.ForceUpdate);
                        EditorJsonUtility.FromJsonOverwrite(_settingsJson, _settings);
                        if (_settingsWasDirty)
                        {
                            EditorUtility.SetDirty(_settings);
                        }
                    });
                }

                foreach (string path in Enumerable.Reverse(Created).Where(Exists))
                {
                    Try(path, () => Require(AssetDatabase.DeleteAsset(path), "消せませんでした"));
                }

                foreach (AnimationClip copy in Copies.Where(copy => copy != null && !EditorUtility.IsPersistent(copy)))
                {
                    Object.DestroyImmediate(copy);
                }

                if (transientRecipe != null && !EditorUtility.IsPersistent(transientRecipe))
                {
                    Object.DestroyImmediate(transientRecipe);
                }

                foreach (string folder in Enumerable.Reverse(Folders).Where(AssetDatabase.IsValidFolder))
                {
                    Try(folder, () => Require(AssetDatabase.DeleteAsset(folder), "消せませんでした"));
                }

                return failures.Count == 0 ? null : string.Join("、", failures);
            }
        }
    }
}
