using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Settings = Yakimannzyuu.YakimaTank.Editor.YakimaTankSetupSettingsV0_8;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>
    /// 「Play で調整」の、作業値と設定の比較・保存・終わった後の案内（SUP-PLY-01）。車両への適用は PlayMode で、見た目は人が確かめる。
    /// 画面は描かない。Play の外で描くと、作業値を捨てるため。
    /// </summary>
    public sealed class YakimaTankPlayPanelTests
    {
        private const string Rate = nameof(Settings.maxTurnRate);
        private const string Mass = nameof(Settings.mass);

        private TestWorkspace _workspace;
        private GameObject _model;
        private Settings _settings;
        private string _path;

        [SetUp]
        public void SetUp()
        {
            _workspace = new TestWorkspace();
            _model = _workspace.CreateModel();
            _settings = _workspace.CreateSettings(_model);
            _path = TestWorkspace.Save(_settings);
        }

        [TearDown]
        public void TearDown()
        {
            _workspace.Dispose();
        }

        [Test]
        public void 変えた項目だけを一覧に出して保存しほかの項目の外からの変更を古い作業値で戻さない()
        {
            WithWindow(window =>
            {
                float rate = _settings.maxTurnRate;
                window.WorkingValues.maxTurnRate = rate + 5f;
                float mass = _settings.mass + 100f;
                _settings.mass = mass;
                TestWorkspace.Save(_settings);

                window.AskSave();

                Assert.That(window.SavePlan.Rows.Select(row => row.Name), Is.EqualTo(new[] { Rate }));
                Assert.That((window.SavePlan.Rows[0].Setting, window.SavePlan.Rows[0].Working), Is.EqualTo(((object)rate, (object)(rate + 5f))));
                Assert.That(_settings.maxTurnRate, Is.EqualTo(rate), "一覧を出しただけで書いた");
                Assert.That(window.ConfirmSave(window.SavePlan), Is.True, string.Join("\n", window.Messages));
                Assert.That((_settings.maxTurnRate, _settings.mass), Is.EqualTo((rate + 5f, mass)));
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(window.SavePlan, Is.Null);
                window.UpdatePlay();
                Assert.That(window.PlayRows.Any(row => row.Changed), Is.False);
            });

            Settings stored = TestWorkspace.Reload(_settings);
            Assert.That(stored.maxTurnRate, Is.EqualTo(_settings.maxTurnRate), "ファイルに入っていない");
        }

        [Test]
        public void 触っていない項目と部位は外から変わった設定に追従し触った項目は残る()
        {
            WithWindow(window =>
            {
                Settings working = window.WorkingValues;
                float rate = _settings.maxTurnRate;
                working.maxTurnRate = rate + 5f;
                _settings.mass += 100f;
                _settings.suspensionDistance += 0.05f;

                window.UpdatePlay();

                Assert.That(window.WorkingValues, Is.SameAs(working));
                Assert.That((working.mass, working.suspensionDistance, working.maxTurnRate),
                    Is.EqualTo((_settings.mass, _settings.suspensionDistance, rate + 5f)));
                Assert.That(window.PlayRows.Where(row => row.Changed).Select(row => row.Name), Is.EqualTo(new[] { Rate }));
                Assert.That(window.PlayProblem(), Is.Null);
            });
        }

        [Test]
        public void 試している項目が設定でも別の値になると残す値を選ぶまで保存しない([Values] bool keepWorking)
        {
            WithWindow(window =>
            {
                float before = _settings.maxTurnRate;
                window.WorkingValues.maxTurnRate = before + 5f;
                _settings.maxTurnRate = before + 9f;
                TestWorkspace.Save(_settings);
                string file = TestWorkspace.Hash(_path);

                window.AskSave();

                Assert.That(window.PlayRows.Single(row => row.Name == Rate).Conflicts, Is.True);
                Assert.That(window.SavePlan, Is.Null);
                Assert.That(window.Messages.Single(), Does.StartWith("Error 作業値を保存しませんでした").And.Contain(YakimaTankFieldLabels.Label(Rate)));

                window.ResolveConflict(Rate, keepWorking);

                Assert.That(TestWorkspace.Hash(_path), Is.EqualTo(file), "選んだだけで書いた");
                Assert.That(window.PlayProblem(), Is.Null);
                Assert.That(window.WorkingValues.maxTurnRate, Is.EqualTo(keepWorking ? before + 5f : before + 9f));
                window.AskSave();
                Assert.That(window.SavePlan != null, Is.EqualTo(keepWorking), "今の設定の値を選べば、保存する差はない");
            });
        }

        [Test]
        public void 設定と作業値が同じ値に変わったなら競合にも保存の対象にもしない()
        {
            WithWindow(window =>
            {
                window.WorkingValues.maxTurnRate += 5f;
                _settings.maxTurnRate = window.WorkingValues.maxTurnRate;

                window.AskSave();

                Assert.That(window.PlayRows.Any(row => row.Changed || row.Conflicts), Is.False);
                Assert.That(window.SavePlan, Is.Null);
                Assert.That(window.PlayProblem(), Is.Null);
            });
        }

        [Test]
        public void 競合した項目を試す前の値へ打ち直すと今の設定に追従し古い値で上書きしない()
        {
            WithWindow(window =>
            {
                float before = _settings.maxTurnRate;
                window.WorkingValues.maxTurnRate = before + 5f;
                _settings.maxTurnRate = before + 9f;
                window.UpdatePlay();
                Assert.That(window.PlayRows.Single(row => row.Name == Rate).Conflicts, Is.True, "前提：競合している");

                window.WorkingValues.maxTurnRate = before;
                window.UpdatePlay();

                Assert.That(window.WorkingValues.maxTurnRate, Is.EqualTo(before + 9f));
                Assert.That(window.PlayRows.Any(row => row.Changed), Is.False);
            });
        }

        [Test]
        public void 一覧を見せた後に同じ未保存の項目がもう一度変わっても書かない()
        {
            WithWindow(window =>
            {
                float rate = _settings.maxTurnRate;
                window.WorkingValues.maxTurnRate = rate + 5f;
                _settings.mass += 100f;
                EditorUtility.SetDirty(_settings);
                window.AskSave();
                YakimaTankSavePlan shown = window.SavePlan;
                Assert.That(shown.Others, Is.EqualTo(new[] { Mass }), "前提");
                _settings.mass += 100f;

                // 押す前の Layout が、先に一覧を取り直した場合。
                window.UpdatePlay();

                Assert.That(window.ConfirmSave(shown), Is.False);
                Assert.That(_settings.maxTurnRate, Is.EqualTo(rate));
                Assert.That(window.SavePlan.OverwritesFile, Is.False);
            });
        }

        [Test]
        public void 未保存の設定のファイルが外で変わったら書かずに上書きになることを示す()
        {
            WithWindow(window =>
            {
                window.WorkingValues.maxTurnRate += 5f;
                window.UpdatePlay();
                _settings.mass += 100f;
                EditorUtility.SetDirty(_settings);
                window.AskSave();
                Assert.That(window.SavePlan.OverwritesFile, Is.False, "前提：ファイルはまだ変わっていない");
                YakimaTankSavePlan shown = window.SavePlan;
                File.AppendAllText(_path, "\n");
                string file = TestWorkspace.Hash(_path);

                Assert.That(window.ConfirmSave(shown), Is.False);

                Assert.That(TestWorkspace.Hash(_path), Is.EqualTo(file));
                Assert.That(window.SavePlan.OverwritesFile, Is.True);
                window.CancelSave();
                window.AskSave();
                Assert.That(window.SavePlan.OverwritesFile, Is.True, "一覧を開き直すと、警告が消えた");
            });
        }

        [Test]
        public void 不正な作業値は保存せず設定のファイルとメモリを変えない()
        {
            WithWindow(window =>
            {
                string file = TestWorkspace.Hash(_path);
                float reload = _settings.reloadTime;
                window.WorkingValues.reloadTime = window.WorkingValues.sendInterval;

                window.AskSave();

                Assert.That(window.SavePlan, Is.Null);
                Assert.That(window.Messages.Single(), Does.StartWith("Error 作業値を保存しませんでした"));
                Assert.That(window.PlayDiagnostics.Select(entry => entry.Diagnostic.Field), Does.Contain(nameof(Settings.reloadTime)));
                Assert.That(YakimaTankPlayTuning.SaveWorkingValues(window.WorkingValues, _settings, new[] { nameof(Settings.reloadTime) }), Is.Not.Null,
                    "画面を通さない保存でも止まる");
                Assert.That((_settings.reloadTime, EditorUtility.IsDirty(_settings)), Is.EqualTo((reload, false)));
                Assert.That(TestWorkspace.Hash(_path), Is.EqualTo(file));
            });
        }

        [Test]
        public void 一覧を見せた後に作業値かメモリかファイルが変わると書かずに一覧を取り直す([Values("作業値", "メモリ", "ファイル")] string changed)
        {
            WithWindow(window =>
            {
                float rate = _settings.maxTurnRate;
                float mass = _settings.mass;
                window.WorkingValues.maxTurnRate = rate + 5f;
                window.AskSave();
                YakimaTankSavePlan shown = window.SavePlan;
                switch (changed)
                {
                    case "作業値":
                        window.WorkingValues.maxTurnRate = rate + 6f;
                        break;
                    case "メモリ":
                        _settings.mass = mass + 100f;
                        EditorUtility.SetDirty(_settings);
                        break;
                    default:
                        // 一覧に出ている項目の設定の値を、Unity の外で書き換える（まだ取り込まれていない）。
                        string[] lines = File.ReadAllLines(_path);
                        int index = Array.FindIndex(lines, line => TestWorkspace.IsField(line, Rate));
                        lines[index] = $"  {Rate}: {rate + 5f}";
                        int other = Array.FindIndex(lines, line => TestWorkspace.IsField(line, Mass));
                        lines[other] = $"  {Mass}: {mass + 100f}";
                        File.WriteAllLines(_path, lines);
                        break;
                }

                string file = TestWorkspace.Hash(_path);

                Assert.That(window.ConfirmSave(shown), Is.False);

                Assert.That(window.Messages.Single(), Does.StartWith("Error 作業値を保存しませんでした"));
                Assert.That(TestWorkspace.Hash(_path), Is.EqualTo(file), "変わったのに書いた");
                Assert.That(window.SavePlan, Is.Not.SameAs(shown));
                if (changed == "ファイル")
                {
                    Assert.That(_settings.mass, Is.EqualTo(mass + 100f), "外からの変更を取り込んでいない");
                    Assert.That(window.SavePlan, Is.Null, "設定が試した値と同じになったので、保存する差がない");
                    return;
                }

                Assert.That(window.SavePlan.Others, Is.EqualTo(changed == "メモリ" ? new[] { Mass } : new string[0]));
                Assert.That(window.ConfirmSave(window.SavePlan), Is.True, "取り直した一覧なら保存できる");
                Assert.That(_settings.maxTurnRate, Is.EqualTo(changed == "作業値" ? rate + 6f : rate + 5f));
            });
        }

        [Test]
        public void 作業値を設定の値に戻すと試した値だけを捨てて設定は変えない()
        {
            WithWindow(window =>
            {
                string file = TestWorkspace.Hash(_path);
                window.WorkingValues.maxTurnRate += 5f;
                window.AskSave();

                window.RevertWorkingValues();

                Assert.That(window.WorkingValues.maxTurnRate, Is.EqualTo(_settings.maxTurnRate));
                Assert.That(window.SavePlan, Is.Null);
                Assert.That(TestWorkspace.Hash(_path), Is.EqualTo(file));
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
            });
        }

        [Test]
        public void 設定を替える前の確認は戻ると破棄では書かず保存では書いてから替える()
        {
            WithWindow(window =>
            {
                float rate = _settings.maxTurnRate;
                window.WorkingValues.maxTurnRate = rate + 5f;

                var panel = new SerializedObject(window);
                panel.FindProperty("playPanel").boolValue = false;
                panel.ApplyModifiedPropertiesWithoutUndo();
                Assert.That((window.Leave(1), window.Leave(2)), Is.EqualTo((false, true)));
                Assert.That(_settings.maxTurnRate, Is.EqualTo(rate));

                // 確認の文に出していない未保存の変更があれば、保存せず、一覧で確かめてもらう。
                _settings.mass += 100f;
                EditorUtility.SetDirty(_settings);
                Assert.That(window.Leave(0), Is.False);
                Assert.That(window.SavePlan.Others, Is.EqualTo(new[] { Mass }));
                Assert.That(_settings.maxTurnRate, Is.EqualTo(rate));
                panel.Update();
                Assert.That(panel.FindProperty("playPanel").boolValue, Is.True, "一覧のある画面へ移っていない");

                TestWorkspace.Save(_settings);
                Assert.That(window.Leave(0), Is.True);
                Assert.That((_settings.maxTurnRate, EditorUtility.IsDirty(_settings)), Is.EqualTo((rate + 5f, false)));
            });
        }

        [Test]
        public void Playを抜けると作業値を捨て保存した設定だけ再生成を案内する([Values] bool save)
        {
            Assert.That(YakimaTankSetupService.Generate(_settings).Succeeded, Is.True);
            string output = TestWorkspace.Hash(_settings.outputPrefabPath);
            WithWindow(window =>
            {
                window.OnPlayModeChanged(PlayModeStateChange.EnteredPlayMode);
                window.WorkingValues.maxTurnRate += 5f;
                if (save)
                {
                    window.AskSave();
                    Assert.That(window.ConfirmSave(window.SavePlan), Is.True, string.Join("\n", window.Messages));
                }

                window.WorkingValues.mass += 100f;
                window.OnPlayModeChanged(PlayModeStateChange.ExitingPlayMode);
                window.OnPlayModeChanged(PlayModeStateChange.EnteredEditMode);

                Assert.That((window.WorkingValues.maxTurnRate, window.WorkingValues.mass), Is.EqualTo((_settings.maxTurnRate, _settings.mass)));
                Assert.That(window.Messages.Any(message => message.Contains("まだ出力 Prefab に入っていません")), Is.EqualTo(save));
                Assert.That(TestWorkspace.Hash(_settings.outputPrefabPath), Is.EqualTo(output), "自動で生成した");
            });
        }

        [Test]
        public void 行の添え書きは設定と作業値と車両の値の違いを言い分ける()
        {
            Assert.That(Row(1f, 1f, null).Note, Is.Null);
            Assert.That(Row(1f, 2f, null).Note, Does.Contain("未確認"));
            Assert.That(Row(1f, 2f, 1f).Note, Does.Contain("未適用").And.Contain("1"));
            Assert.That(Row(1f, 2f, 2f).Note, Does.Contain("適用済み").And.Contain("未保存"));
            Assert.That(Row(2f, 2f, 1f).Note, Does.Contain("未適用"), "保存した後でも、車両が前の値なら未適用");
            Assert.That(Row(2f, 2f, 2f).Note, Is.Null);
        }

        [Test]
        public void 値を受ける部品が欠けた車両を見分ける()
        {
            Assert.That(YakimaTankSetupService.Generate(_settings).Succeeded, Is.True);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_settings.outputPrefabPath);
            Assert.That(YakimaTankRuntimeValues.MissingReceivers(prefab), Is.Empty);
            var empty = new GameObject("Empty");
            try
            {
                Assert.That(YakimaTankRuntimeValues.MissingReceivers(empty), Is.EquivalentTo(YakimaTankRuntimeValues.Receivers));
            }
            finally
            {
                Object.DestroyImmediate(empty);
            }
        }

        private static YakimaTankPlayRow Row(object setting, object working, object applied)
        {
            return new YakimaTankPlayRow(Rate, setting, setting, working, applied);
        }

        private void WithWindow(Action<YakimaTankSetupWindow> use)
        {
            var window = ScriptableObject.CreateInstance<YakimaTankSetupWindow>();
            try
            {
                var serialized = new SerializedObject(window);
                serialized.FindProperty("settings").objectReferenceValue = _settings;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                use(window);
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }
    }
}
