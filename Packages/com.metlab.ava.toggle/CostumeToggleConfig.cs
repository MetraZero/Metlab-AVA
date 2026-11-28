// v0.13.0
// 衣装トグル・ウィザードの設定データ（アバターに付く設定コンポーネント）。
// このコンポーネント自体はビルドに含めない想定（置かれるオブジェクトは EditorOnly タグ）。
// ここには「どんなカテゴリ・アイテム・コーディネイトがあるか」だけを保持し、
// 実際の Modular Avatar 部品は Editor 側のジェネレーターが生成する（非破壊）。
// v0.13.0: アップロード時に存在しないオブジェクト（自分か親が EditorOnly／アバター外）の判定を追加
//          （ExistsInBuild / BuildObjects / BuildShapes / ItemExistsInBuild / ItemExcludedInBuild）。
//          生成とウィンドウの警告表示で共通に使う。
// v0.12.0: 「すべてのコーディネイトでON(onInAllPresets)」を復活。各コーデの指定に関係なく常にON扱い（コーデ欄ではロック表示）。
//          排他カテゴリではフラグ付きアイテム（先頭）が全コーデで選択される。旧データの自動移行（MigrateLegacy）は廃止。
// v0.11.0: コーディネイトごとに「OFFにする」を明示指定できるようにした（指定なし／ON／OFF の3状態）。
//          PresetEntry.on=false を「明示OFF」として扱う。排他カテゴリ用に「すべて外す」(PresetEntry.clearGroup) を追加。
//          コーデ適用結果の判定を ResolvePresetItem に一本化（ウィンドウのプレビューと生成で共通）。
// v0.10.0: 対象オブジェクト／素体の「アバターからの階層パス」を保存時に記録（objectPaths / rendererPath）。
//          テンプレート・バックアップ（.asset）はシーン参照を保持できないため、読込時にこのパスから紐づけを復元する。
// v0.9.0: コーディネイトで「指定なし」の部品を外さず今の状態のまま残せるようにした。
//         カテゴリ: keepIfUnsetInPreset（そのまま）／アイテム: presetUnsetMode（カテゴリに従う/そのまま/OFF、アイテム優先）。
//         「すべてのコーディネイトでON(onInAllPresets)」は廃止。既存データは MigrateLegacy() で各コーデのONへ書き換える。
// v0.8.0: メニューの並び（ブロック単位）を返す BuildMenuBlocks を追加。ウィンドウのツリー表示と生成の順序を一致させる。
//         コーディネイトフォルダの位置（先頭/末尾）を選べるように coordinatePlacement を追加。

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace Metlab.Toggle
{
    /// <summary>1つのトグル項目（1ボタン）。対象オブジェクトをまとめてON/OFFする。</summary>
    [Serializable]
    public class CostumeItem
    {
        public string name = "アイテム";
        [Tooltip("メニューに表示するアイコン（任意）")]
        public Texture2D icon;
        public List<GameObject> objects = new List<GameObject>();
        // objects と同じ並びの階層パス（アバタールートからの相対）。保存時に記録し、読込時の紐づけ復元に使う
        [HideInInspector] public List<string> objectPaths = new List<string>();
        [Tooltip("初期状態でONにするか")]
        public bool defaultOn = false;

        [Tooltip("ここに指定したアイテム/カテゴリがONのとき、このアイテムを自動で隠す（複数指定=ORで、いずれかONなら隠す）")]
        public List<ItemRef> hideWhen = new List<ItemRef>();

        [Tooltip("自動で表示（手動トグルを作らない下地レイヤー向け）。隠す条件があれば条件OFF時のみ、条件が無ければ常時表示")]
        public bool autoShowWhenUncovered = false;

        [Tooltip("コーディネイトで指定が無いときの扱い。カテゴリに従う／そのまま（外さない）／OFF。カテゴリ設定よりこちらが優先")]
        public PresetUnsetMode presetUnsetMode = PresetUnsetMode.Inherit;

        [Tooltip("ONにすると、すべてのコーディネイトでONにする（各コーデの指定より優先。コーデ欄ではOFFにできない）。自動表示アイテムでは無効")]
        public bool onInAllPresets = false;

        /// <summary>「すべてのコーディネイトでON」が有効か（自動表示アイテムはコーデの対象外なので無効）。</summary>
        public bool IsOnInAllPresets => onInAllPresets && !autoShowWhenUncovered;

        [Tooltip("着用時に素体などのブレンドシェイプを変更/削除（クリッピング対策）。自動表示アイテムでは無効")]
        public List<BodyShape> bodyShapes = new List<BodyShape>();
    }

    /// <summary>コーディネイトで「指定なし」のアイテムをどう扱うか。</summary>
    public enum PresetUnsetMode
    {
        Inherit = 0, // カテゴリの設定に従う
        Keep = 1,    // そのまま（今の状態を変えない）
        Off = 2,     // OFF にする（従来の挙動）
    }

    /// <summary>着用時に変更する素体ブレンドシェイプ1件（MA ShapeChanger に生成）。</summary>
    [Serializable]
    public class BodyShape
    {
        [Tooltip("対象の SkinnedMeshRenderer を持つ GameObject（素体など）")]
        public GameObject renderer;
        // renderer の階層パス（アバタールートからの相対）。保存時に記録し、読込時の紐づけ復元に使う
        [HideInInspector] public string rendererPath = "";
        [Tooltip("ブレンドシェイプ名")]
        public string shapeName = "";
        [Tooltip("設定する値(0-100)。削除ONのときは無視")]
        [Range(0f, 100f)] public float value = 100f;
        [Tooltip("ONにするとメッシュを削除（ブレンドシェイプで動く範囲を消す）。OFFは値をセット")]
        public bool delete = false;
    }

    /// <summary>別アイテム（またはカテゴリ）を指し示す参照。</summary>
    [Serializable]
    public class ItemRef
    {
        public string groupName;
        public string itemName;
        [Tooltip("ONならカテゴリ全体を参照（そのカテゴリのどれかがONで条件成立）。itemName は無視")]
        public bool category = false;
    }

    /// <summary>トグル項目のまとまり（サブメニュー1つ分）。</summary>
    [Serializable]
    public class CostumeGroup
    {
        public string name = "カテゴリ";
        [Tooltip("メニューに表示するアイコン（任意）")]
        public Texture2D icon;
        [Tooltip("所属フォルダ名（任意）。同じ名前のカテゴリが着替え内の1つの中間フォルダにまとまる。空なら着替え直下に置く")]
        public string section = "";
        [Tooltip("ONにすると、このカテゴリ内では同時に1つしか選べない（排他／ラジオ）")]
        public bool exclusive = false;
        [Tooltip("ONにすると、コーディネイトで指定が無いこのカテゴリのアイテムを外さず今の状態のまま残す（アイテム側の設定が優先）")]
        public bool keepIfUnsetInPreset = false;
        public List<CostumeItem> items = new List<CostumeItem>();
    }

    /// <summary>
    /// コーディネイトが各アイテムをどの状態にするかの1件。
    /// on=true: ONにする／on=false: OFFにする（明示）。エントリが無いアイテムは「指定なし」。
    /// clearGroup=true のときはカテゴリ全体への指定（排他カテゴリの「すべて外す」）で、itemName / on は使わない。
    /// </summary>
    [Serializable]
    public class PresetEntry
    {
        public string groupName;
        public string itemName;
        public bool on;
        [Tooltip("ONならカテゴリ全体を外す指定（排他カテゴリ用）。itemName は無視")]
        public bool clearGroup = false;
    }

    /// <summary>コーディネイト内での1アイテムの指定状態。</summary>
    public enum PresetItemState
    {
        Unset = 0, // 指定なし（カテゴリ/アイテムの「指定が無いとき」設定に従う）
        On = 1,    // ONにする
        Off = 2,   // OFFにする
    }

    /// <summary>複数アイテムの組合せを1ボタンで呼び出すコーディネイト。</summary>
    [Serializable]
    public class CostumePreset
    {
        public string name = "コーディネイト";
        [Tooltip("メニューに表示するアイコン（任意）")]
        public Texture2D icon;
        public List<PresetEntry> entries = new List<PresetEntry>();

        /// <summary>このコーデでのアイテムの指定状態（指定なし／ON／OFF）。</summary>
        public PresetItemState GetState(string groupName, string itemName)
        {
            if (entries == null) return PresetItemState.Unset;
            bool off = false;
            foreach (var e in entries)
            {
                if (e == null || e.clearGroup || e.groupName != groupName || e.itemName != itemName) continue;
                if (e.on) return PresetItemState.On; // ON と OFF が重複していたら ON を優先
                off = true;
            }
            return off ? PresetItemState.Off : PresetItemState.Unset;
        }

        /// <summary>このコーデでのアイテムの指定状態を設定する（指定なし＝エントリ削除）。</summary>
        public void SetState(string groupName, string itemName, PresetItemState state)
        {
            if (entries == null) entries = new List<PresetEntry>();
            entries.RemoveAll(e => e == null || (!e.clearGroup && e.groupName == groupName && e.itemName == itemName));
            if (state != PresetItemState.Unset)
                entries.Add(new PresetEntry { groupName = groupName, itemName = itemName, on = state == PresetItemState.On });
        }

        /// <summary>このコーデでカテゴリ全体を外す指定（排他カテゴリの「すべて外す」）になっているか。</summary>
        public bool IsGroupCleared(string groupName)
            => entries != null && entries.Any(e => e != null && e.clearGroup && e.groupName == groupName);

        public void SetGroupCleared(string groupName, bool cleared)
        {
            if (entries == null) entries = new List<PresetEntry>();
            entries.RemoveAll(e => e == null || (e.clearGroup && e.groupName == groupName));
            if (cleared)
                entries.Add(new PresetEntry { groupName = groupName, itemName = "", on = false, clearGroup = true });
        }
    }

    /// <summary>中間フォルダ（section）のアイコン指定。</summary>
    [Serializable]
    public class SectionIcon
    {
        public string sectionName;
        public Texture2D icon;
    }

    /// <summary>コーディネイトフォルダをメニューのどこに置くか。</summary>
    public enum CoordinatePlacement
    {
        Last = 0,   // カテゴリ/フォルダの後ろ（従来どおり）
        First = 1,  // カテゴリ/フォルダの前
    }

    /// <summary>
    /// メニュー上の1マス分のまとまり。フォルダ付きカテゴリはフォルダ単位で1ブロック、フォルダなしカテゴリは1つで1ブロック。
    /// groupIndices は groups の添字（フォルダ内の並び順＝リスト順）。
    /// </summary>
    public class MenuBlock
    {
        public string section;                          // 空ならフォルダなしカテゴリ
        public List<int> groupIndices = new List<int>();
        public bool IsFolder => !string.IsNullOrEmpty(section);
    }

    [AddComponentMenu("")] // 手動追加はさせず、ツールからのみ付与する
    [DisallowMultipleComponent]
    public class CostumeToggleConfig : MonoBehaviour
    {
        public List<CostumeGroup> groups = new List<CostumeGroup>();
        public List<CostumePreset> presets = new List<CostumePreset>();
        [Tooltip("中間フォルダ（身体/服など）のアイコン指定")]
        public List<SectionIcon> sectionIcons = new List<SectionIcon>();

        // --- オプション（メニュー構成） ---
        [Tooltip("親フォルダ名（単一フォルダにまとめる場合、この中にカテゴリとコーディネイトが入る）")]
        public string menuName = "衣装";

        [Tooltip("ONの場合、カテゴリとコーディネイトを1つの親フォルダ配下にまとめる")]
        public bool wrapInFolder = true;

        [Tooltip("コーディネイトのフォルダ名")]
        public string coordinateMenuName = "コーディネイト";

        [Tooltip("コーディネイトのフォルダをメニューの先頭/末尾どちらに置くか")]
        public CoordinatePlacement coordinatePlacement = CoordinatePlacement.Last;

        [Tooltip("エクスプレッションメニューの起点。未指定ならアバターのメインメニューへ追加。指定するとそのメニューへ追加")]
        public VRCExpressionsMenu installTargetMenu;

        [Tooltip("直近に生成した MA 部品のルート（再生成時に作り直す）")]
        public GameObject generatedRoot;

        /// <summary>
        /// メニューに並ぶ順のブロック一覧。フォルダはリスト内で初めて現れた位置に置き、同じフォルダのカテゴリはその中にリスト順で入る。
        /// ウィンドウのツリー表示・構成プレビュー・生成のすべてがこの順序に従う。
        /// </summary>
        public List<MenuBlock> BuildMenuBlocks()
        {
            var blocks = new List<MenuBlock>();
            var folderBlocks = new Dictionary<string, MenuBlock>();
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                if (g == null) continue;
                if (string.IsNullOrEmpty(g.section))
                {
                    var b = new MenuBlock { section = "" };
                    b.groupIndices.Add(i);
                    blocks.Add(b);
                    continue;
                }
                if (!folderBlocks.TryGetValue(g.section, out var fb))
                {
                    fb = new MenuBlock { section = g.section };
                    folderBlocks[g.section] = fb;
                    blocks.Add(fb);
                }
                fb.groupIndices.Add(i);
            }
            return blocks;
        }

        /// <summary>
        /// コーディネイトで指定が無いとき、このアイテムを「そのまま」にするか（false なら OFF にする）。
        /// アイテムの設定が「カテゴリに従う」以外ならアイテム優先。
        /// </summary>
        public static bool KeepsWhenUnset(CostumeGroup group, CostumeItem item)
        {
            if (item != null && item.presetUnsetMode == PresetUnsetMode.Keep) return true;
            if (item != null && item.presetUnsetMode == PresetUnsetMode.Off) return false;
            return group != null && group.keepIfUnsetInPreset;
        }

        /// <summary>排他カテゴリで「すべてのコーディネイトでON」が付いた先頭アイテム。無ければ null（あれば全コーデでこれに固定）。</summary>
        public static CostumeItem LockedExclusiveItem(CostumeGroup group)
            => group?.items?.FirstOrDefault(it => it != null && it.IsOnInAllPresets);

        /// <summary>
        /// 排他カテゴリで、このコーデが選択しているアイテム。「すべてのコーディネイトでON」のアイテムがあればそれ（固定）、
        /// 無ければ最初にON指定されたもの。どちらも無ければ null。
        /// </summary>
        public static CostumeItem SelectedExclusiveItem(CostumePreset preset, CostumeGroup group)
        {
            if (preset == null || group?.items == null) return null;
            var locked = LockedExclusiveItem(group);
            if (locked != null) return locked;
            return group.items.FirstOrDefault(it => it != null && preset.GetState(group.name, it.name) == PresetItemState.On);
        }

        /// <summary>
        /// コーデを適用したとき、このアイテムがどうなるか。true=ONにする／false=OFFにする／null=そのまま（触らない）。
        /// ウィンドウのプレビューと生成（Parameter Driver）の両方がこの判定に従う。
        /// 優先順: 排他カテゴリの選択（「すべてのコーデでON」固定を含む） → 排他カテゴリの「すべて外す」
        ///        → 「すべてのコーデでON」 → アイテムの明示ON/OFF → 指定なし時の設定（そのまま/OFF）。
        /// </summary>
        public static bool? ResolvePresetItem(CostumePreset preset, CostumeGroup group, CostumeItem item)
        {
            if (preset == null || group == null || item == null) return null;
            if (group.exclusive)
            {
                var selected = SelectedExclusiveItem(preset, group);
                if (selected != null) return ReferenceEquals(selected, item);
                if (preset.IsGroupCleared(group.name)) return false;
            }
            if (item.IsOnInAllPresets) return true;
            switch (preset.GetState(group.name, item.name))
            {
                case PresetItemState.On: return true;
                case PresetItemState.Off: return false;
                default: return KeepsWhenUnset(group, item) ? (bool?)null : false;
            }
        }

        // =============================================================
        //  アップロード時の存在判定（EditorOnly 等で消えるものを除外）
        // =============================================================

        private const string EditorOnlyTag = "EditorOnly";

        /// <summary>
        /// このオブジェクトがアップロード後のアバターに残るか。
        /// null（未設定／Missing）、自分か親のいずれかが EditorOnly タグ、アバターの外にある場合は false。
        /// avatarRoot が null のときはアバター外の判定を省く。
        /// </summary>
        public static bool ExistsInBuild(GameObject go, Transform avatarRoot)
        {
            if (go == null) return false;
            for (var cur = go.transform; cur != null; cur = cur.parent)
            {
                if (cur.CompareTag(EditorOnlyTag)) return false;
                if (avatarRoot != null && cur == avatarRoot) return true;
            }
            return avatarRoot == null; // ルートまで辿ってもアバターに当たらない＝アバター外
        }

        /// <summary>アイテムの対象オブジェクトのうち、アップロード後に残るもの。</summary>
        public static List<GameObject> BuildObjects(CostumeItem item, Transform avatarRoot)
            => item?.objects == null
                ? new List<GameObject>()
                : item.objects.Where(o => ExistsInBuild(o, avatarRoot)).Distinct().ToList();

        /// <summary>アイテムの素体シェイプ指定のうち、アップロード後も有効なもの。</summary>
        public static List<BodyShape> BuildShapes(CostumeItem item, Transform avatarRoot)
            => item?.bodyShapes == null
                ? new List<BodyShape>()
                : item.bodyShapes.Where(s => s != null && !string.IsNullOrEmpty(s.shapeName) &&
                                             ExistsInBuild(s.renderer, avatarRoot)).ToList();

        /// <summary>
        /// アップロード後もこのアイテムのスイッチに意味があるか（false ならスイッチを作らない）。
        /// 対象オブジェクトを割り当てているアイテムは、それが1つ以上残るときだけ有効
        /// （服が消えるのに素体シェイプだけ変わるスイッチは作らない）。
        /// 対象オブジェクトを持たないシェイプ専用アイテムは、有効なシェイプが残れば有効。
        /// </summary>
        public static bool ItemExistsInBuild(CostumeItem item, Transform avatarRoot)
        {
            if (item == null) return false;
            bool hasAssignedObjects = item.objects != null && item.objects.Any(o => o != null);
            if (hasAssignedObjects) return BuildObjects(item, avatarRoot).Count > 0;
            return BuildShapes(item, avatarRoot).Count > 0;
        }

        /// <summary>
        /// 割り当て済みの対象があるのに、すべてアップロード時に消える（EditorOnly 等）ため除外されるアイテムか。
        /// 未設定のアイテム（別の警告で扱う）は false。
        /// </summary>
        public static bool ItemExcludedInBuild(CostumeItem item, Transform avatarRoot)
        {
            if (item == null) return false;
            bool assigned = (item.objects != null && item.objects.Any(o => o != null)) ||
                            (item.bodyShapes != null && item.bodyShapes.Any(s => s != null && s.renderer != null));
            return assigned && !ItemExistsInBuild(item, avatarRoot);
        }

        // =============================================================
        //  シーン参照の保存／復元（階層パス）
        // =============================================================

        /// <summary>現在のシーン参照から階層パスを記録する（テンプレート保存・バックアップの直前に呼ぶ）。参照が無いものは既存パスを残す。</summary>
        public void RecordPaths(Transform avatarRoot)
        {
            if (avatarRoot == null || groups == null) return;
            foreach (var g in groups)
            {
                if (g?.items == null) continue;
                foreach (var it in g.items)
                {
                    if (it == null) continue;
                    if (it.objects == null) it.objects = new List<GameObject>();
                    var old = it.objectPaths ?? new List<string>();
                    var paths = new List<string>();
                    for (int i = 0; i < it.objects.Count; i++)
                    {
                        string p = it.objects[i] != null ? RelativePath(avatarRoot, it.objects[i].transform) : null;
                        paths.Add(p ?? (i < old.Count ? old[i] : ""));
                    }
                    it.objectPaths = paths;

                    if (it.bodyShapes == null) continue;
                    foreach (var bs in it.bodyShapes)
                    {
                        if (bs == null || bs.renderer == null) continue;
                        string p = RelativePath(avatarRoot, bs.renderer.transform);
                        if (p != null) bs.rendererPath = p;
                    }
                }
            }
        }

        /// <summary>
        /// 記録済みの階層パスから、外れている（null の）シーン参照を復元する。パスで見つからなければ、
        /// アバター内で名前が一意に一致するオブジェクトを採用する。既に割り当て済みの参照は触らない。
        /// </summary>
        public void RestoreReferences(Transform avatarRoot, out int restored, out int notFound)
        {
            int ok = 0, ng = 0;
            restored = 0; notFound = 0;
            if (avatarRoot == null || groups == null) return;
            var all = avatarRoot.GetComponentsInChildren<Transform>(true);

            GameObject Resolve(string path)
            {
                if (string.IsNullOrEmpty(path)) return null;
                if (path == ".") return avatarRoot.gameObject;
                var t = avatarRoot.Find(path);
                if (t != null) return t.gameObject;
                string leaf = path.Substring(path.LastIndexOf('/') + 1);
                var hits = all.Where(x => x != avatarRoot && x.name == leaf).Take(2).ToList();
                return hits.Count == 1 ? hits[0].gameObject : null;
            }

            foreach (var g in groups)
            {
                if (g?.items == null) continue;
                foreach (var it in g.items)
                {
                    if (it == null) continue;
                    if (it.objects == null) it.objects = new List<GameObject>();
                    var paths = it.objectPaths ?? new List<string>();
                    for (int i = 0; i < paths.Count; i++)
                    {
                        while (it.objects.Count <= i) it.objects.Add(null);
                        if (it.objects[i] != null || string.IsNullOrEmpty(paths[i])) continue;
                        var go = Resolve(paths[i]);
                        if (go != null) { it.objects[i] = go; ok++; } else ng++;
                    }

                    if (it.bodyShapes == null) continue;
                    foreach (var bs in it.bodyShapes)
                    {
                        if (bs == null || bs.renderer != null || string.IsNullOrEmpty(bs.rendererPath)) continue;
                        var go = Resolve(bs.rendererPath);
                        if (go != null) { bs.renderer = go; ok++; } else ng++;
                    }
                }
            }
            restored = ok; notFound = ng;
        }

        /// <summary>avatarRoot からの相対パス（"A/B/C"）。root 自身は "."、root 配下でなければ null。</summary>
        private static string RelativePath(Transform root, Transform t)
        {
            if (t == root) return ".";
            var parts = new List<string>();
            for (var cur = t; cur != null; cur = cur.parent)
            {
                if (cur == root) { parts.Reverse(); return string.Join("/", parts); }
                parts.Add(cur.name);
            }
            return null;
        }

        /// <summary>
        /// groups をブロック順に並べ直す（同じフォルダのカテゴリを連続させる）。並び替え操作の後に呼ぶ。
        /// null 要素は末尾に残す。
        /// </summary>
        public void ApplyMenuBlocks(List<MenuBlock> blocks)
        {
            var ordered = new List<CostumeGroup>();
            foreach (var b in blocks)
                foreach (int i in b.groupIndices)
                    ordered.Add(groups[i]);
            foreach (var g in groups)
                if (g == null) ordered.Add(null);
            groups = ordered;
        }
    }
}
