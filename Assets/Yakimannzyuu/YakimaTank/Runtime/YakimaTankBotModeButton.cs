using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDKBase;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 行のモードのボタン 1 個（#6 SPEC §4）。押すと、自分の <see cref="mode"/> への変更を行に頼む。インスタンスの誰でも押せる。
    /// 面は、確定したモードの「選択」、この端末で押して結果を待つ「要求中」、それ以外の「通常」のどれか 1 つ。
    /// 押しただけでは選択を動かさない。受理されなかった押下を、選ばれたように見せないため。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class YakimaTankBotModeButton : UdonSharpBehaviour
    {
        public const int FaceUnset = -1;
        public const int FaceNormal = 0;
        public const int FaceSelected = 1;
        public const int FacePending = 2;

        [Header("生成時に入れる参照")]
        public YakimaTankBotPanelRow row;

        /// <summary>このボタンが選ぶモード。生成の後は変えない。</summary>
        public int mode;

        public GameObject normalFace;
        public GameObject selectedFace;
        public GameObject pendingFace;
        public Text labelText;

        [Header("状態（実行中に変わる）")]
        public int displayFace = FaceUnset;

        /// <summary>面を書き換えた数。変わらない間は増えない。</summary>
        public int displayWrites;

        public override void Interact()
        {
            if (Utilities.IsValid(row))
            {
                row._RequestMode(mode);
            }
        }

        /// <summary>行の表示の値から面を決め、変わったときだけ書く。</summary>
        public void _RefreshFace()
        {
            if (!Utilities.IsValid(row))
            {
                return;
            }

            int face = FaceOf(mode, row.displayMode, row.displayPendingMode);
            if (face == displayFace)
            {
                return;
            }

            displayFace = face;
            displayWrites++;
            if (Utilities.IsValid(normalFace))
            {
                normalFace.SetActive(face == FaceNormal);
            }

            if (Utilities.IsValid(selectedFace))
            {
                selectedFace.SetActive(face == FaceSelected);
            }

            if (Utilities.IsValid(pendingFace))
            {
                pendingFace.SetActive(face == FacePending);
            }

            if (Utilities.IsValid(labelText))
            {
                labelText.text = LabelText(mode, face);
            }
        }

        // ---- 計算（EditMode で確かめる） ----

        /// <summary>面。確定したモードと要求中のモードが同じなら、確定を優先する。</summary>
        public static int FaceOf(int mode, int confirmedMode, int pendingMode)
        {
            if (mode == confirmedMode)
            {
                return FaceSelected;
            }

            return mode == pendingMode ? FacePending : FaceNormal;
        }

        public static string ModeText(int mode)
        {
            switch (mode)
            {
                case YakimaTankBotModeSettings.ModeNone:
                    return "なし";
                case YakimaTankBotModeSettings.ModeMove:
                    return "移動だけ";
                case YakimaTankBotModeSettings.ModeAttack:
                    return "攻撃もする";
                default:
                    return "—";
            }
        }

        /// <summary>選択と要求中は、色だけに頼らず文字でも出す。</summary>
        public static string LabelText(int mode, int face)
        {
            string label = ModeText(mode);
            if (face == FaceSelected)
            {
                return label + "\n【選択中】";
            }

            return face == FacePending ? label + "\n要求中" : label;
        }
    }
}
