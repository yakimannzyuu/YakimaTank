using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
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

    public sealed class YakimaTankTrackClipSaveResult
    {
        public bool Succeeded;

        /// <summary>書く前に止めた理由。このときは何も書いていない。</summary>
        public readonly List<YakimaTankTrackClipDiagnostic> Diagnostics = new List<YakimaTankTrackClipDiagnostic>();

        /// <summary>書いている途中で失敗した理由。書いたものは元に戻した（戻せなかったものがあれば、その旨も書く）。</summary>
        public string Error;

        /// <summary>保存した側の出力。失敗したときは空。</summary>
        public readonly List<YakimaTankTrackClipOutput> Outputs = new List<YakimaTankTrackClipOutput>();

        /// <summary>
        /// 保存したレシピ。保存していない新しいレシピを渡したときは、その写しを正規の場所に保存したもので、渡したレシピは保存しない。以後はこちらを使う。
        /// </summary>
        public YakimaTankTrackClipRecipe Recipe;

        public YakimaTankTrackClipOutput Output(YakimaTankTrackSides side)
        {
            return Outputs.FirstOrDefault(output => output.Side == side);
        }
    }

    /// <summary>
    /// 履帯のクリップ（#17）の正規の出力の保存。設定の GUID のフォルダの Track_L.anim・Track_R.anim と、レシピ（Editor/TrackRecipe.asset）。
    /// レシピが記録した出力だけを上書きし、所有を確かめられなければ何も書かずに止める。今回作る側のクリップとレシピのほかには触れない。
    /// 途中で失敗すれば、上書きしたファイルを元のバイトに戻し、今回作ったアセットとフォルダだけを消す。設定には書き込まない。
    /// </summary>
    public static class YakimaTankTrackClipAssets
    {
        /// <summary>テストで、書く直前に失敗させるための口（書くアセットのパスを受け取る）。</summary>
        internal static Action<string> BeforeWriteForTests;

        /// <summary>テストで、書いた後・読み直しの前に、ファイルを変えるか失敗させるための口。</summary>
        internal static Action<string> AfterWriteForTests;

        public static string ClipPathFor(YakimaTankSetupSettings settings, YakimaTankTrackSides side, string root = YakimaTankTrackClipRecipe.OutputRoot)
        {
            string folder = YakimaTankTrackClipRecipe.FolderFor(settings, root);
            return folder == null ? null : folder + "/" + YakimaTankTrackClipGenerator.ClipName(side) + ".anim";
        }

        /// <summary>
        /// 選んだ側の正規の出力先と、新しく作るか上書きするかを決める（何も書かない）。上書きしてよいのは、正規のパスにあるクリップが、
        /// 正規の場所のレシピが出力として記録したものと同じとき。レシピがない・移された、記録した出力が移された、記録にないアセットがあるときは止める。
        /// </summary>
        public static YakimaTankTrackClipOutputPlan Plan(
            YakimaTankSetupSettings settings,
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
            YakimaTankSetupSettings settings,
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
            if (!build.Succeeded)
            {
                result.Diagnostics.AddRange(build.Diagnostics);
                return result;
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
                return result;
            }

            Write(recipe, build, plan, result);
            return result;
        }

        private static YakimaTankTrackClipOutput PlanSide(
            YakimaTankSetupSettings settings,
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

        private static void Write(YakimaTankTrackClipRecipe recipe, YakimaTankTrackClipBuild build, YakimaTankTrackClipOutputPlan plan, YakimaTankTrackClipSaveResult result)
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
                result.Error = exception.Message;
                string failures = undo.Run(newRecipe ? stored : null);
                if (failures != null)
                {
                    result.Error += " 元に戻せなかったもの: " + failures;
                }
            }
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
