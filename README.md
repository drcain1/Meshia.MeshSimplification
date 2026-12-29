<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset=".github/images/meshia-kai-logo-dark.png">
    <source media="(prefers-color-scheme: light)" srcset=".github/images/meshia-kai-logo-light.png">
    <img alt="Meshia Kai (Meshia 改)" src=".github/images/meshia-kai-logo-light.png" width="380">
  </picture>
</p>

# Meshia Kai

[English](#english) · [日本語](#日本語) · [VPM repository](https://drcain1.github.io/Meshia.MeshSimplification/vpm/) · [Releases](https://github.com/drcain1/Meshia.MeshSimplification/releases) · [API documentation](https://drcain1.github.io/Meshia.MeshSimplification/)

## Compatibility notice: d4rkAvatarOptimizer / 互換性について

**Using this fork with d4rkAvatarOptimizer is not supported.** Its maintainer [stated that lilToon support is not planned](https://github.com/d4rkc0d3r/d4rkAvatarOptimizer/issues/154#issuecomment-3092514365). If you encounter a problem with both tools enabled, disable d4rkAvatarOptimizer and check whether it still occurs before reporting it here. This notice does not apply to **anatawa12's Avatar Optimizer (AAO)**, which is a separate tool.

**このフォークと d4rkAvatarOptimizer の併用はサポート対象外です。** 同ツールの開発者は、[lilToon への対応予定はないと述べています](https://github.com/d4rkc0d3r/d4rkAvatarOptimizer/issues/154#issuecomment-3092514365)。併用時に問題が起きた場合は、d4rkAvatarOptimizer を無効にしても再現するか確認してから、このフォークへ報告してください。**anatawa12 氏の Avatar Optimizer（AAO）** は別のツールであり、この注意事項の対象ではありません。

## English

[Install](#installation) · [Get started](#how-to-use) · [Tune the result](#keeping-texture-details-and-shape) · [Troubleshoot](#troubleshooting)

Reduce a VRChat avatar's triangle count in Unity, preview the result, and adjust individual meshes where detail matters. **Meshia Kai** is an independent fork of Meshia by Ram.Type-0, maintained by DrCain.

### What this fork adds

- **FA-QEM simplification with texture-mapping, hair-strand, facial blendshape, seam, pose, and layer awareness** to preserve clothing patterns, shading details, thin visible outer hair strands (**Preserve hair strands**), facial expressions (**Preserve Facial BlendShapes (Experimental)** and automatic face material-slot masking on mixed `Body` meshes), split UV/normal seams (with synchronized seam-group collapse), active non-zero rest blendshapes, bending humanoid joints (**Pose-aware joint simplification**), and tight layered outfits (**Avoid clipping between layers**).
- **A shared avatar triangle budget with role-weighted Auto Adjust**, giving faces, hands, bodies, hair, and PhysBone clothing higher priority than rigid accessories based on actual NDMF build measurements, plus manual control over each mesh and non-destructive hints for inactive toggleable meshes.
- **Per-mesh shape, deformation, and area protection**, including borders, seams, bone weights, joint support (knees, elbows, wrists, ankles, and fingers), and **Protected areas** (painted masks, blendshapes, material slots, and bone weights).
- **Non-Read/Write mesh support in Unity Editor**, **AAO and Modular Avatar cut preparation**, fast repeated slider edits through reusable FA-QEM previews, and **side-by-side coexistence** with Ram.Type-0's Meshia and Meshia Kai 1.0–1.3.x via an independent package ID (`io.github.drcain1.meshia-kai`) and built-in settings migration tool.

Meshia keeps the existing material assignments and texture images. It changes geometry and can adjust UV coordinates; it does not bake, resize, or compress textures. Skin weights and blendshapes are carried through simplification, but their appearance can change, so check expressions and movement as well as the resting pose.

### Installation

Use **Unity 2022.3 or later**. For VRChat projects, use the editor version supported by the VRChat SDK.

1. Add the [fork's VPM repository](https://drcain1.github.io/Meshia.MeshSimplification/vpm/) to VCC or ALCOM.
2. Make these dependency repositories available:
   - [anatawa12](https://vpm.anatawa12.com/vpm.json) for **Custom Localization for Editor Extension** 1.x, version 1.2.1 or later.
   - [nadena](https://vpm.nadena.dev/vpm.json) for **NDMF** and **Modular Avatar**, used by the avatar workflow below.
3. Install **Meshia Kai** (`io.github.drcain1.meshia-kai`). Existing Meshia Kai 1.0–1.3.8 users can also simply update their legacy package to **1.3.9 (Compatibility Bridge)** in VCC or ALCOM, which automatically installs **Meshia Kai 1.4.0+** side-by-side while keeping unmigrated scenes and prefabs working.

Meshia Kai 1.4+ uses its own package ID (`io.github.drcain1.meshia-kai`), C# namespaces (`MeshiaKai.MeshSimplification.*`), and Unity asset GUIDs, so it **coexists cleanly alongside upstream Meshia and legacy Meshia Kai 1.0–1.3.x** while you migrate existing avatars in place via the Inspector header button or `Tools > Meshia Kai > Migrate old settings (selected hierarchy)`. Do not leave both old and new simplifier components enabled on the same avatar at build time. Back up an existing project before migrating, and see the [migration guide](docs/FORK_DISTRIBUTION.md#switching-an-existing-project) for details. AAO is optional.

For Git/UPM installs, install the VPM dependencies separately: Unity Package Manager does not resolve `vpmDependencies`.

### How to use

1. Create a child GameObject directly under the avatar root and add **Meshia Cascading Avatar Mesh Simplifier**.
2. Review the mesh list. Uncheck anything you want to leave untouched, especially a face with important expressions or face tracking. Pure face meshes (including a face-only `Body`) start excluded; mixed `Body` meshes combining face slots with body, ears, or attachments automatically add a face **Material slots** mask and start enabled (failing closed if existing user masks leave detected face slots exposed).
3. Set **Requested Triangle Budget**. New components start with role-aware **Aggressive** defaults; switch to **Conservative** for stricter protection across all meshes, or **Extreme** if you need more reduction.
4. Leave **Auto Adjust** on to distribute the budget across eligible meshes. With it off, **Adjust** distributes the budget when clicked.
5. Click **Analyze Build**. With Auto Adjust on, Meshia measures the complete NDMF result and tries to fit the budget. With it off, analysis only measures the result.
6. Keep **Enable NDMF Preview** on while tuning the mesh sliders. Check expressions, bent joints, and outfit toggles, then run **Analyze Build** again before uploading.

![Meshia Kai cascading inspector with the measured avatar total and per-mesh output sliders](.github/images/cascading-avatar-inspector.png)

For a single mesh, add **Meshia Mesh Simplifier** (`MeshiaMeshSimplifier`) to its object instead. New components use FA-QEM; existing components keep their saved algorithm and settings.

### Reading the counts and adjusting meshes

| Display | Meaning |
| --- | --- |
| **Measured output** at the top | The avatar's total from a successful NDMF analysis of the current settings. |
| **Estimated output** | An estimate after edits. Run Analyze Build to verify it after all build tools have run. |
| **Output / Original** on a mesh row | Meshia's measured output before later tools, followed by its input count after supported cuts. Changing supported AAO Remove by BlendShape selections refreshes Original and the slider range, including Undo/Redo. |

A slider requests an output count. If protection prevents reaching it, the field shows the achieved count and an amber **!** explains the difference. **—** means unmeasured, a gray **?** means out of date, and a blue **…** means an edit is pending. The spinner beside the budget stays visible while calculations or preview updates are running.

Use each row's controls to tune the result:

- **Checkbox:** include or exclude that mesh from simplification.
- **Lock:** keep its allocation fixed during redistribution.
- **Cogwheel:** change its algorithm, texture preservation, and protection settings. **Preview UVs** compares the original and simplified UV layouts.
- **Marker or `/`:** open fine-tuning. Use **Reduce output by**, measure the reduction, then **Apply reduction** to keep the saving instead of giving it to other meshes.

With **Auto Adjust** on, lowering a slider returns allocation to other unlocked meshes; raising it takes allocation from them. Undo restores the edit and redistribution together. FA-QEM reuses cached simplification sequences across slider edits, preview, and Analyze Build verification passes, though the first edit or a change to cuts or protections may take longer.

**The budget is a goal, not a guaranteed result.** Analyze Build may run several verification builds. Auto Adjust weights budget reductions by detected mesh role (protecting faces, hands, bodies, hair, and PhysBone clothing more strongly than general clothing and rigid accessories). It respects exclusions, locks, and protections; if automatic fitting cannot reach the target range, it stops early once remaining headroom is exhausted, restores the starting allocations, and reports the lowest reachable total. Use **Find ways to reduce** to review the largest contributors, unmapped surviving meshes or inactive toggleable meshes (with **Add to Meshia** for scene-backed meshes), and protection-floor hints. Turning a protection off is always a separate choice.

### Presets and protection

Presets set how much change simplification can make. They leave algorithms, triangle allocations, locks, and exclusions in place, but replace the mesh protection options. Apply a preset before making individual adjustments.

| Preset | Behavior |
| --- | --- |
| **Conservative** | Tight shape limits (`0.0005`), strong automatic bone-weight protection, and full joint-transition protection across all meshes. Retains the most geometry. |
| **Aggressive** | Default for new components and **Reset**. World-scaled shape limits on clothing (`~1 mm`, clamped `0.001–0.0025`). Keeps deformation protection on detected face, anatomical body (with tighter bone-weight limits), flexing PhysBone-driven clothing, knee/elbow-spanning clothing (such as tights, stockings, pants, and long sleeves), hand/glove (with tighter `0.0006` surface and bone-weight limits so gloves curl cleanly), and hair meshes—with finger transitions plus exact elbow, knee, wrist, and ankle pairs—while avoiding false positives from long sleeves touching wrists, rigid PhysBone accessories, or non-hair accessories inside hair prefabs. |
| **Extreme** | Looser world-scaled shape limits on clothing (`~3.0 mm`, clamped `0.002–0.005`), modest relaxation on hair, flexing PhysBone, and knee/elbow-spanning clothing (`~1.5 mm`, clamped `0.0012–0.002`) with bone-weight, border, and knee/elbow joint protection kept active, curl-safe hand/glove bounds (`0.0008` surface with tight weights), looser limits on unlocked regions of explicitly masked protected meshes (capped at `0.0015` on anatomical bodies and `0.002` on other protected meshes), and automatic opt-in + rebalance of eligible excluded FA-QEM face meshes (with **Preserve Facial BlendShapes (Experimental)** unless all detected face material slots are already locked). |

Detection combines VRChat face/eyelid descriptor links, facial blendshapes, humanoid coverage, Modular Avatar bone merges, dominant hand/finger weight ratios, and hair prefab/material/bone names. The active matching preset button is highlighted, a role summary appears beneath the preset row, and **Add to Meshia** inherits the active preset. **Conservative** and **Aggressive** leave excluded faces unchecked; **Extreme** auto-enables eligible excluded FA-QEM face meshes with facial blendshape or face-slot protection.

The protection icon cycles **gray → yellow → green**:

- **Gray — No protection:** bypasses shape, texture, and deformation guards. This can create holes or damage the mesh. Clicking once restores geometry protection only (yellow).
- **Yellow:** geometry protection only, or a partial custom selection. Clicking once promotes the mesh straight to **green** with at least **Conservative** geometry and deformation limits (preserving any tighter custom limits)—useful when a close-fitting stocking, shoe, or sleeve clips under **Aggressive**.
- **Green:** geometry and deformation protection enabled with the mesh's settings. Clicking once turns off protections (gray) while keeping your saved geometry settings.

Green does not mean every setting is equally strict (for example, **Aggressive** uses looser limits on the body than **Conservative**). New cascading avatar components start with role-aware **Aggressive** defaults; existing saved components and package updates keep their saved settings.

### Keeping texture details and shape

#### Protected areas: painted masks, blendshapes, material slots & bone weights

Use **Protected areas** when one mesh contains both an area you want to reduce and an area you want Meshia to leave unchanged, such as a face with tracking blendshapes, a face material slot on a combined body mesh, a clothing shrink region, or specific rigged parts like hair strands, ears, tails, or ribbons. Each entry supports **Painted texture**, **BlendShape**, **Material slots**, or **Bone weights** mode, and multiple entries combine on the same mesh.

1. Use **FA-QEM** and open the mesh's **cogwheel → Protected areas**. Add an entry and choose **Mode**:
   - **Painted texture:** Choose the **Material slot** and assign a mask texture (**Create** and **Edit** use the optional [MaskTextureEditor](https://github.com/nekobako/MaskTextureEditor); imported masks also work without it). Paint **white to keep geometry unchanged** and **black to allow reduction**, then **Save** in the painter. Unsaved brush strokes do not affect Meshia's preview or build.
   - **BlendShape:** Choose **All blendshapes**, **Selected blendshapes** (via the searchable picker), or **Name filter** (comma-separated substrings or `*`/`?` wildcards such as `vrc.v_*, Eye*`). Adjust **Move threshold (mm)** (`0.01` default; `0` protects any moved vertex) and optionally **Expand area (mm)** to grow protection along the connected mesh surface around moved vertices across UV seams without jumping air gaps.
   - **Material slots:** Choose one or more **Material slots** (via the searchable picker) to leave those entire submeshes unchanged without creating a mask texture—for example, protecting face/eye material slots while reducing the rest of a shared `Body` mesh.
   - **Bone weights:** Choose **Selected bones** (via the searchable hierarchy picker, Hierarchy drag-and-drop, or **Pick in Scene** eyedropper) or **Name filter** (comma-separated substrings or `*`/`?` wildcards such as `*Finger*, Hair_*`). Toggle **Include child bones** to cover descendant chains, adjust **Min weight** (combined weight threshold across matched bones), and optionally **Expand area (mm)** along the mesh surface. Works across Modular Avatar `Merge Armature` bone merges.
2. Check the live locked vertex/triangle count summary and use **Show area** to inspect the protected triangles in the Scene view. Adjust the triangle slider, check expressions and movement, and run **Analyze Build** before uploading.

Painted masks use **UV0** and apply per material slot; triangles touching white paint and coincident seam vertices can expand the protected boundary, overlapping UV islands share the painted selection, and gray paint is a threshold rather than a gradual strength. BlendShape entries inspect all frames of matched blendshapes directly on the mesh, Bone weights entries sum each vertex's weights across matched bones (including Modular Avatar merged bones), and BlendShape, Material slots, and Bone weights entries also protect coincident seam vertices.

**Unprotected areas are not forced to shrink:** border, shape, texture-mapping, and deformation protections can still retain geometry. Protected areas remain active even with Extreme or the gray protection icon; disable the entry to release it. A heavily protected mesh may not reach its target.

Protected areas are supported with FA-QEM. A nonempty protected area on another algorithm keeps the mesh unchanged. Missing mask data, empty/unmatched blendshape, material-slot, or bone selections, unresolvable bone hierarchies, or (for painted masks) an incompatible upstream UV/vertex/material layout also keeps the mesh unchanged with a Console warning. Protected areas do not prevent another tool from cutting geometry or modifying the result later in the build.

#### Texture mapping

Under **cogwheel → FA-QEM Options**, leave **Preserve texture mapping** on and start at **Medium (5000)**. This is the default for new settings.

| Strength | Value | Use |
| --- | --- | --- |
| Low | 1000 | Give texture mapping less influence. |
| Medium | 5000 | Starting point for balancing texture detail and shape. |
| High | 10000 | Try when patterns still distort at Medium, then recheck shape and shading. |

Choose a strength or edit the number beside it. Higher is not always better, and texture strength does not repair holes. Texture-mapping preservation remains experimental.

#### Shape and movement

- **Preserve Border Edges** helps keep open edges such as hems, necklines, and hair-card outlines intact. **Lock Coincident Split Vertices** helps prevent cracks at split seams. Both start on. Under **FA-QEM Options**, **Allow Synchronized Seam Collapse** lets FA-QEM collapse coincident UV/normal seam partners together without opening cracks while keeping true open borders protected.
- **Maximum Surface Deviation** limits movement away from the original surface. Start at **0.0005** if a mesh develops holes or dents. Smaller positive values protect more; larger values allow more change. **0 disables this limit.** Values are relative to each mesh's size, so one value will not suit every mesh.
- **Avoid clipping between layers** (under **Advanced options**; enabled by default for new components) measures world-space gaps to neighboring active avatar meshes and automatically tightens FA-QEM surface deviation per vertex wherever layers sit within 3 mm, reducing poke-through on tight layered outfits.
- **Pose-aware joint simplification** (under **Advanced options**; enabled by default for new components) samples representative bent humanoid poses to guide FA-QEM edge collapses around bending elbows, knees, wrists, hips, and fingers, and FA-QEM also accounts for non-zero rest blendshapes active on the renderer.
- **Preserve Hair Strands** (enabled automatically on detected hair meshes under all presets) combines multi-view visibility, local strand width, PhysBone/DynamicBone swing poses, and strand-break deferral so occluded inner locks simplify before thin visible bangs, ahoge, braids, and strand tips.
- **Safe face / mixed-`Body` decimation & Preserve Facial BlendShapes (Experimental)**: Mixed face+body/attachment meshes automatically mask detected face material slots on initial setup/Reset (or via the one-click **Protect Face Slots** button, which re-enables or merges into an existing **Material slots** entry with Undo). For unmasked face geometry, **Preserve Facial BlendShapes (Experimental)** uses facial blendshape deformation envelopes and active-weight flip guards in FA-QEM to help preserve visemes, eyelids, and MMD/VRCFT expressions; presets skip it automatically when all detected face slots are already locked by **Material slots** masks.
- **Manual below-floor reduction** lets you push an individual protected FA-QEM slider below its protection floor using staged fallback relaxation (marked with an amber **!** and a one-click **Restore to protection floor** option in the marker popup), while Auto Adjust always stops at the protection floor.
- **Protect skinning weights** limits changes to bone weights across collapses. With FA-QEM, **Automatically protect deforming meshes** also detects connected humanoid knee, elbow, wrist, and ankle transitions. **Pin Vertices at Joint Bends** and **Joint Protection Bones** let you lock additional joint bend loops, including fingers.
- **Non-Read/Write meshes** are supported automatically in the Unity Editor and NDMF pipeline without requiring `Read/Write Enabled` on imported FBX assets.

Tighter protection can leave more triangles than requested. Give a sensitive mesh more of the budget and reduce another one instead. Check moving poses: an acceptable resting shape does not prove that a knee, elbow, or expression will deform well.

#### AAO and Modular Avatar cuts

FA-QEM prepares supported **AAO Remove Mesh By BlendShape** cuts before simplification, and **Adjust**, **Reset**, and **Analyze Build** budget using post-cut triangle and per-submesh counts for supported AAO and Modular Avatar cuts. Keep **Preserve Border Edges** on to protect the new openings. This requires AAO **1.9 or later**, a non-inverted selection, and the default clamped interpolation. Permanent MA cuts already present are treated as open borders; toggleable MA cuts receive visibility-transition protection. Use the normal AAO and MA releases—modified packages are not needed.

With border protection on, Meshia also protects nearby clothing openings and bending regions around supported AAO cuts. This overlap protection is experimental and can retain extra triangles. It does not cover every pair of close layers, such as a tie against a shirt. Check both meshes while bending joints and switching outfits.

### Troubleshooting

| Problem | What to try |
| --- | --- |
| **Still over budget** | Open **Find ways to reduce**. Review large meshes, fixed allocations, and geometry that is always hidden. Try a stronger preset or adjust individual meshes, then analyze again. Hair with many borders and seams may need a larger allocation. |
| **Holes, dents, or cracks** | Check that protection is not gray. Lower **Maximum Surface Deviation** to a smaller positive value and keep border/seam protection on. Compare with the original; these settings do not repair existing holes. |
| **Looks fine until it bends** | Click the affected mesh's yellow protection icon once to promote it to green (**Conservative** geometry and deformation protection), and give it more triangles if needed. For clothing clipping, inspect both the body and clothing in the same pose. |
| **Texture detail looks worse only after building** | Check later texture-processing tools as well as Meshia. Meshia does not resize or compress textures; compare the built result with those tools disabled or configured to preserve the affected texture. |

For permanently hidden body geometry, [AAO Remove Mesh By BlendShape](https://vpm.anatawa12.com/avatar-optimizer/en/docs/reference/remove-mesh-by-blendshape/) or [MA Shape Changer in Delete mode](https://modular-avatar.nadena.dev/docs/reference/reaction/shape-changer) can help. Shrinking a body part or hiding it with a shader does not remove its triangles. Keep any regions needed by outfit toggles; animated MA deletion can hide geometry without lowering the reported count.

### Other algorithms and C# use

Choose an algorithm per mesh under its cogwheel, or use **Advanced options → Algorithm for All Meshes** to apply one across the list.

| Algorithm | Use |
| --- | --- |
| **FA-QEM** | Default, with texture-mapping and shape-preservation controls. |
| **Blender Decimate** | Alternative collapse algorithm derived from Blender. |
| **Meshia** | The original Meshia algorithm and its preservation/interpolation options. |
| **UV Loop Dissolve** | Removes suitable edge loops; falls back to Blender Decimate when needed to continue reduction. |

Meshia also works as a Unity library using Burst and the Job System, with synchronous, asynchronous, and batch APIs. See the [C# example](#c-api) below and [API documentation](https://drcain1.github.io/Meshia.MeshSimplification/). Implementation settings are defined in [MeshSimplifierOptions](Runtime/MeshSimplifierOptions.cs) and [FaQemOptions](Runtime/FaQemOptions.cs).

---

## 日本語

[インストール](#インストール) · [使い方](#使い方) · [見た目の調整](#テクスチャの細部と形状を保つ) · [困ったときは](#困ったときは)

Unity で VRChat アバターの三角形数を減らし、プレビューを見ながらメッシュごとに調整できるツールです。**Meshia 改**（Meshia Kai）は、Ram.Type-0 氏の Meshia を元に DrCain が開発している独立したフォークです。

### このフォークの追加機能

- **テクスチャ・髪の毛束・表情ブレンドシェイプ・シーム・ポーズ・重ね着を考慮した FA-QEM**：軽量化時の UV 歪みや陰影崩れを抑えつつ、外側から見える細い毛束を守る**髪の毛束を保持**、複合 `Body` メッシュの顔マテリアル自動保護や**表情ブレンドシェイプを保持（実験的）**、分割シームの同期折りたたみ、有効なブレンドシェイプ形状の考慮、曲げポーズを参照する**ポーズ考慮の関節軽量化**、密着した衣装の**重ね着の貫通を防止**に対応しています。
- **ロール優先度付きのアバター全体予算配分**：NDMF ビルドの実測値を使い、顔・手・素体・髪・揺れもの衣装を剛体アクセサリより優先して自動調整し、メッシュごとの手動調整や非表示の切替対象メッシュの検出ヒントも備えています。
- **メッシュごとの形状・変形・領域保護**：境界、シーム、ボーンウェイト、関節付近（膝・肘・手首・足首・指）に加え、**保護する領域**（ペイントマスク・ブレンドシェイプ・マテリアルスロット・ボーンウェイト）で部分的な保護ができます。
- **Read/Write 無効メッシュ対応・AAO/MA カット対応・旧版との共存**：Unity エディター上で `Read/Write` がオフのメッシュをそのまま処理でき、FA-QEM のプレビュー再利用で高速に操作できます。独立したパッケージ ID（`io.github.drcain1.meshia-kai`）と内蔵の設定移行ツールにより、元の Meshia や Meshia 改 1.0–1.3.x と共存しながら安全に移行できます。

元のマテリアルの割り当てとテクスチャ画像を使います。形状や UV 座標は変わることがありますが、テクスチャのベイク・縮小・圧縮は行いません。ボーンウェイトやブレンドシェイプも引き継ぎますが、見た目が変わる場合があるため、静止状態だけでなく表情や動きも確認してください。

### インストール

**Unity 2022.3 以降**が必要です。VRChat プロジェクトでは、VRChat SDK が対応するエディターのバージョンを使用してください。

1. [このフォークの VPM リポジトリ](https://drcain1.github.io/Meshia.MeshSimplification/vpm/)を VCC または ALCOM に追加します。
2. 依存パッケージ用のリポジトリを追加します。
   - [anatawa12](https://vpm.anatawa12.com/vpm.json)：**Custom Localization for Editor Extension** 1.x（1.2.1 以上）。
   - [nadena](https://vpm.nadena.dev/vpm.json)：以下のアバター向け手順で使う **NDMF** と **Modular Avatar**。
3. **Meshia Kai**（`io.github.drcain1.meshia-kai`）をインストールします。すでに旧 Meshia 改 1.0–1.3.8 を導入している場合は、VCC・ALCOM で旧パッケージを **1.3.9（互換ブリッジ）** へ更新するだけでも **Meshia Kai 1.4.0+** が自動で共存導入され、未移行のシーンや Prefab もそのまま動作します。

Meshia 改 1.4 以降は独立したパッケージ ID（`io.github.drcain1.meshia-kai`）、名前空間（`MeshiaKai.MeshSimplification.*`）、アセット GUID を使用するため、**元の Meshia や旧 Meshia 改 1.0–1.3.x と同じプロジェクトに共存**できます。既存アバターの設定はインスペクター上部のボタンまたは `Tools > Meshia Kai > Migrate old settings (selected hierarchy)` から移行してください（ビルド時に新旧両方のコンポーネントを同じアバター上で有効のままにしないでください）。移行前にプロジェクトをバックアップし、詳しくは[移行ガイド（英語）](docs/FORK_DISTRIBUTION.md#switching-an-existing-project)を参照してください。AAO は任意です。

Git / UPM から導入する場合、VPM の依存パッケージは別途インストールしてください。Unity Package Manager は `vpmDependencies` を自動解決しません。

### 使い方

1. アバターのルート直下に子 GameObject を作成し、**Meshia Cascading Avatar Mesh Simplifier** を追加します。
2. メッシュ一覧を確認し、変更したくないもののチェックを外します。特に、表情やフェイストラッキングを使う顔を確認してください。顔のみのメッシュ（顔単体の `Body` を含む）は初期状態で対象外になります。顔と素体・耳・付属物が一体化した複合 `Body` メッシュは、検出された顔マテリアルスロットに自動で**マテリアルスロット**保護を追加したうえで有効になります（既存の保護設定が顔スロットを覆っていない場合は安全のため自動有効化しません）。
3. **目標三角形数** を設定します。新規コンポーネントはロール自動判定付きの **中（Aggressive）** 相当の保護で始まります。全メッシュをより厳しく守りたい場合は **弱**、さらに減らしたい場合は **強** を選んでください。
4. **自動調整** をオンにすると、対象メッシュに予算を配分します。オフの場合は **調整** を押したときに配分します。
5. **ビルド解析** を押します。自動調整がオンなら、NDMF ビルドの結果を実測し、予算に収まるよう調整します。オフなら計測のみ行います。
6. **NDMFプレビューを有効化** をオンにして、メッシュごとのスライダーを調整します。表情、曲げた関節、衣装の切り替えを確認し、アップロード前にもう一度 **ビルド解析** を実行してください。

![アバター全体の実測値とメッシュごとの出力スライダーを表示した Meshia 改インスペクター](.github/images/cascading-avatar-inspector-ja.png)

単体のメッシュには、そのオブジェクトに **Meshia Mesh Simplifier**（`MeshiaMeshSimplifier`）を追加します。新規コンポーネントは FA-QEM を使用し、既存のコンポーネントは保存済みのアルゴリズムと設定を維持します。

### 数値の見方とメッシュごとの調整

| 表示 | 意味 |
| --- | --- |
| 上部の **実測出力数** | 現在の設定で正常に完了した NDMF 解析による、アバター全体の三角形数です。 |
| **推定出力数** | 編集後の推定値です。後続ツールの処理を含む最終結果は、ビルド解析で確認します。 |
| 各行の **出力 / 元の三角形数** | 後続ツールで処理する前の Meshia の実測出力と、対応するカットを反映した軽量化前の入力数です。対応する AAO Remove by BlendShape の選択を変更すると、元の数とスライダーの上限も更新されます。元に戻す・やり直しにも対応します。 |

スライダーでは希望する出力数を指定します。保護によって届かない場合は、実際に達成できた数を表示し、黄橙色の **!** で違いを説明します。**—** は未計測、灰色の **?** は古い計測値、青の **…** は編集の反映待ちです。計算やプレビューの更新中は、三角形数予算の横にスピナーが表示されます。

各行の操作は次のとおりです。

- **チェックボックス**：軽量化するメッシュを選びます。
- **鍵**：再配分の際に、そのメッシュの配分を固定します。
- **歯車**：アルゴリズム、テクスチャ保護、形状・変形保護を設定します。**UVをプレビュー** で元の UV と軽量化後の UV を比較できます。
- **マークまたは `/`**：微調整を開きます。**減らす三角形数** を指定して計測し、**削減を適用** すると、削減分を他のメッシュへ再配分せずに残せます。

**自動調整** がオンの場合、スライダーを下げると他の固定されていないメッシュへ配分を戻し、上げると他のメッシュから配分を移します。「元に戻す」で編集と再配分をまとめて取り消せます。FA-QEM はスライダー操作・プレビュー・ビルド解析の検証パス間で計算結果を再利用しますが、初回やカット・保護設定を変えた後は時間がかかる場合があります。

**目標数まで必ず減らせるわけではありません。** ビルド解析では複数回の検証ビルドを行う場合があります。自動調整はメッシュのロール（顔・手・素体・髪・揺れもの衣装・一般衣装・剛体アクセサリ）に応じた重みで予算を配分します。対象外・固定・保護の設定は維持し、自動調整で目標範囲に届かない場合は削減余地が尽きた時点で早期に終了して開始時の配分に戻し、到達可能な最小三角形数を案内します。**削減方法を確認** で三角形数の多いメッシュ、Meshia に未登録のまま残っているメッシュや非表示の切替対象メッシュ（シーン上のメッシュは **Meshiaに追加** から追加可能）、保護による削減下限のヒントを確認できます。保護を自動で解除することはありません。

### プリセットと保護

プリセットは、軽量化でどこまで形状や変形の変化を許容するかを設定します。アルゴリズム、三角形数の配分、固定、対象外の設定は維持しますが、各メッシュの保護設定は置き換えます。個別の調整をする前に選んでください。

| プリセット | 動作 |
| --- | --- |
| **弱（Conservative）** | 厳しい形状上限（`0.0005`）、強い自動ボーンウェイト保護、および全メッシュへの関節保護を適用します。残る三角形数は最も多くなります。 |
| **中（Aggressive）** | 新規コンポーネントおよび **リセット** の既定です。衣装にはメッシュサイズに応じた表面ずれ上限（約 `1 mm`、`0.001–0.0025` の範囲）を適用します。検出した顔・素体（厳しめのウェイト保護）・変形する PhysBone 衣装・膝や肘をまたぐ衣装（タイツ・ストッキング・パンツ・長袖など）・手/手袋（指を曲げた際の崩れを抑える `0.0006` の表面上限と厳しめのウェイト保護）・髪では変形保護を維持し、指の関節に加えて肘・膝・手首・足首をペア単位で保護しつつ、長袖の袖口・剛体の PhysBone 小物・髪プレハブ内の非髪アクセサリの誤判定を抑えます。 |
| **強（Extreme）** | 衣装（約 `3.0 mm`、`0.002–0.005`）や、保護する領域が明示されたメッシュの非保護部分（素体は `0.0015`、その他の保護メッシュは `0.002` 上限）で表面の移動をさらに許容しつつ、手/手袋は指曲げに耐える保護（`0.0008` と厳しめのウェイト保護）を維持し、髪・変形する PhysBone 衣装・膝や肘をまたぐ衣装もボーンウェイト・境界・関節の保護を保ったまま緩やかに緩和（約 `1.5 mm`、`0.0012–0.002`）します。また、除外中の対象 FA-QEM 顔メッシュを自動有効化して再配分します（検出された顔スロットがすべてマテリアル保護で固定されていない場合は**表情ブレンドシェイプを保持（実験的）**を有効化）。 |

検出には VRChat のリップシンク／まぶた設定、表情ブレンドシェイプ、ヒューマノイド対応情報、Modular Avatar のボーン結合、手・指のウェイト比率、および髪プレハブ・マテリアル・ボーン名を使用します。一致するプリセットボタンが強調表示され、内訳サマリーが表示されるほか、**Meshiaに追加** でも現在のプリセット設定を引き継ぎます。**弱**・**中**は除外中の顔メッシュを有効にしませんが、**強**は条件を満たす FA-QEM 顔メッシュを表情ブレンドシェイプまたは顔スロット保護付きで自動有効化します。

保護アイコンはクリックするたびに **灰 → 黄 → 緑** と切り替わります。

- **灰・保護なし**：形状、テクスチャ、変形の保護を無効にします。穴や形状の崩れが生じる場合があります。1回クリックすると形状のみの保護（黄）に戻ります。
- **黄**：形状のみの保護、または一部だけ有効にした設定です。1回クリックすると **緑** になり、少なくとも **弱（Conservative）** 相当の形状・変形保護へ引き上げます（より厳しいカスタム値は維持します）。「中」でストッキング・靴・袖などが貫通する場合の1クリック対策に便利です。
- **緑**：そのメッシュの設定で、形状と変形の保護が有効です。1回クリックすると保存済みの形状設定を保ったまま保護なし（灰）になります。

緑でも、すべての設定が同じ厳しさとは限りません（例えば「中」の素体は「弱」より緩い上限を使います）。新規のアバター軽量化コンポーネントはロール自動判定付きの「中」相当で始まりますが、既存コンポーネントやパッケージ更新では保存済みの設定を維持します。

### テクスチャの細部と形状を保つ

#### 保護する領域：ペイントマスク・ブレンドシェイプ・マテリアルスロット・ボーンウェイト

**保護する領域** は、フェイストラッキング用の顔、共有素体メッシュ上の顔マテリアル、衣装の干渉回避シェイプ、あるいは特定の髪束・耳・尻尾・リボンなど、同じメッシュの中で軽量化する部分と変更したくない部分を分けたい場合に使います。項目ごとに **ペイントテクスチャ**、**ブレンドシェイプ**、**マテリアルスロット**、**ボーンウェイト** 方式を選べ、同じメッシュに複数の項目を組み合わせられます。

1. **FA-QEM** を選び、メッシュの **歯車 → 保護する領域** に項目を追加して **方式** を選びます。
   - **ペイントテクスチャ：** **マテリアルスロット** とマスク画像を指定します（**作成** と **編集** には任意の [MaskTextureEditor](https://github.com/nekobako/MaskTextureEditor) を利用でき、導入していなくても用意した画像を指定できます）。**白は変更せず保持、黒は軽量化を許可**する領域です。塗り終えたらペイント画面で **Save** を押してください。未保存の描画は Meshia のプレビューやビルドに反映されません。
   - **ブレンドシェイプ：** **すべてのブレンドシェイプ**、**選択したブレンドシェイプ**（検索付きピッカー）、または **名前フィルター**（カンマ区切りの部分一致や `vrc.v_*, Eye*` のような `*`/`?` ワイルドカード）を選べます。**移動しきい値 (mm)**（初期値 `0.01`、`0` で移動する全頂点を保護）や、必要に応じて **範囲を拡張 (mm)** を指定すると、移動頂点の周囲をメッシュ表面に沿って UV シームをまたいで拡張保護します（離れたパーツへ空間を飛び越えて広がることはありません）。
   - **マテリアルスロット：** 検索付きピッカーで1つ以上の **マテリアルスロット** を選ぶと、マスク画像を作らずにそのサブメッシュ全体を保護できます（共有の `Body` メッシュで顔や目のマテリアルだけを残したい場合などに便利です）。
   - **ボーンウェイト：** **選択したボーン**（検索付き階層ピッカー、ヒエラルキーからのドラッグ＆ドロップ、または **シーンで選択** スポイト）あるいは **名前フィルター**（カンマ区切りの部分一致や `*Finger*, Hair_*` のような `*`/`?` ワイルドカード）でボーンを指定します。**子ボーンを含める** で配下のボーン階層もまとめて対象にでき、**最小ウェイト**（一致ボーン合計ウェイトの下限）や **範囲を拡張 (mm)** も調整可能です。Modular Avatar の `Merge Armature` によるボーン統合にも対応しています。
2. 固定される頂点数・三角形数のリアルタイム表示と **領域を表示** で保護される三角形をシーンビュー上で確認し、スライダーで調整します。表情や動きを確認して、アップロード前に **ビルド解析** を実行してください。

ペイントマスクは **UV0** を使い、マテリアルスロットごとに適用されます。白に触れる三角形全体や同じ位置のシーム頂点も保護するため、塗った範囲より境界が広がる場合があります。UV が重なる部分は同時に選択され、灰色はしきい値で判定されます。ブレンドシェイプ保護は一致したシェイプの全フレームを対象にし、ボーンウェイト保護は一致したボーン（Modular Avatar 統合ボーンを含む）の頂点ごとの合計ウェイトで判定します。ブレンドシェイプ保護・マテリアルスロット保護・ボーンウェイト保護でも同じ位置のシーム頂点を合わせて保護します。

**保護対象外にしても必ず削減されるわけではありません。** 境界・形状・テクスチャ・変形の保護は引き続き適用されます。プリセット「強」や灰色の保護アイコンでも、保護する領域の設定は維持されます。解除する場合は該当項目をオフにしてください。保護する範囲が広いと目標数まで減らせない場合があります。

保護する領域は FA-QEM 向けです。他のアルゴリズムで保護対象がある場合は、そのメッシュを変更しません。マスク画像やブレンドシェイプ・マテリアルスロット・ボーンの指定が空・不一致の場合、ボーン階層を解決できない場合、またはペイントマスクで先行処理により UV・頂点・マテリアル構成が対応しなくなった場合も、メッシュを保持して Console に警告を表示します。他のツールによるカットや後続の変更を防ぐものではありません。

#### テクスチャ

**歯車 → FA-QEM設定 → テクスチャの歪みを抑える** をオンにして、まずは **中（5000）** から試してください。新しい設定ではこの状態が初期値です。

| 強さ | 数値 | 使い方 |
| --- | --- | --- |
| 弱 | 1000 | テクスチャの保持を重視する度合いを下げます。 |
| 中 | 5000 | テクスチャの模様（UV）の保持と形状のバランスを確認するための開始値です。 |
| 強 | 10000 | 「中」でもテクスチャの模様が歪む場合に試し、形状や陰影も再確認します。 |

強さを選ぶか、隣の数値欄を編集できます。強くすれば常に良くなるわけではなく、穴を修復する設定でもありません。テクスチャ保護は引き続き実験的な機能です。

#### 形状と動き

- **境界エッジを保持** は、裾・襟ぐり・板状の髪などの開いた境界を保ちます。**同じ位置にある分離頂点の固定** は、分離したシームに亀裂ができるのを抑えます。どちらも初期値はオンです。**FA-QEM 設定** の **シームの同期折りたたみを有効化** を使うと、真の開放境界を守ったまま UV・法線シームのペアを隙間なく同時に折りたためます。
- **元の表面からのずれの上限（Maximum Surface Deviation）** は、元の表面からの移動を制限します。穴やへこみができる場合は **0.0005** を目安にしてください。小さい正の値ほど厳しく、大きい値ほど変化を許容します。**0 は制限なし**です。メッシュの大きさに対する比率なので、同じ値がすべてのメッシュに適するわけではありません。
- **重ね着の貫通を防止**（**詳細設定**内、新規コンポーネントでは既定オン）は、他の有効なアバターメッシュと 3 mm 以内で近接する頂点ごとに FA-QEM の形状許容誤差を自動で引き締め、密着した重ね着の貫通を抑えます。
- **ポーズ考慮の関節軽量化**（**詳細設定**内、新規コンポーネントでは既定オン）は、肘・膝・手首・股関節・指などを曲げた代表的なヒューマノイドポーズを参照して FA-QEM の辺の折りたたみを誘導します。また、レンダラー上で有効になっている 0 以外のブレンドシェイプ形状も自動で考慮します。
- **髪の毛束を保持（Preserve Hair Strands）**（検出された髪メッシュでは全プリセットで自動有効）は、多視点の可視性・毛束幅・PhysBone/DynamicBone の揺れポーズ・細束の断絶回避を組み合わせ、内側に隠れた髪から優先して軽量化し、前髪やアホ毛・毛先のシルエットを保ちます。
- **顔・複合 `Body` メッシュの安全な軽量化と表情ブレンドシェイプ保護（実験的）**：顔と素体・付属物が一体化したメッシュは、初期設定・リセット時に検出された顔マテリアルスロットを自動で保護します（また、1クリックの**顔スロットを保護**ボタンで既存のマテリアルスロット保護を再有効化・統合できます）。マテリアル保護されていない顔形状には、FA-QEM の**表情ブレンドシェイプを保持（実験的）**がブレンドシェイプ変形エンベロープと反転ガードでリップシンク・まばたき・MMD/VRCFT 表情の崩れを抑えます（検出された顔スロットがすべてマテリアル保護で固定されている場合、プリセットでは重複適用しません）。
- **保護下限を下回る手動削減** では、保護付きの FA-QEM メッシュをスライダーで保護下限より下へ手動調整できます（段階的な緩和を適用し、黄橙色の **!** とポップアップ内の **保護下限へ戻す** で1クリック復帰できます。自動調整は保護下限で停止します）。
- **スキニングウェイトを保護** は、頂点統合時のボーンウェイトの変化を制限します。FA-QEM の **変形するメッシュを自動保護** は、接続されたヒューマノイドの膝・肘・手首・足首の境界も検出します。**関節の曲げ部分の頂点を固定** と **関節を保護するボーン** で、指などの曲げ部分の保護を追加できます。
- **Read/Write 無効メッシュ** も、Unity エディターおよび NDMF ビルド上で FBX の `Read/Write` をオンにすることなく自動で処理できます。

保護を強めると、指定した数より多くの三角形が残る場合があります。崩れやすいメッシュには多めに配分し、別のメッシュで削減量を確保してください。静止状態で問題なくても、膝・肘・表情を動かした状態で確認が必要です。

#### AAO・Modular Avatar のカット

FA-QEM は、対応する **AAO Remove Mesh By BlendShape** のカットを軽量化前に反映し、**調整**・**リセット**・**ビルド解析**でも対応する AAO・MA カット後の三角形数とサブメッシュ数で予算配分を行います。**境界エッジを保持** をオンにして、新しくできる切り口を保護してください。AAO **1.9 以降**、反転していない選択、既定のクランプ補間が必要です。MA が先に行った恒久的なカットは開いた境界として扱い、表示を切り替える MA のカットでは表示・非表示の境界を保護します。通常配布の AAO・MA に対応しており、改造版は不要です。

境界保護がオンの場合、対応する AAO の切り口に近い衣装の開口部と、関連する変形範囲も保護します。この重なりの保護は実験的で、三角形数が増える場合があります。ネクタイとシャツのような近接したメッシュすべてを対象にするものではありません。関節を曲げたり衣装を切り替えたりして、両方のメッシュを確認してください。

### 困ったときは

| 症状 | 確認すること |
| --- | --- |
| **予算を超えている** | **削減方法を確認** を開き、大きいメッシュ、固定配分、常に隠れている形状を見直します。強めのプリセットや個別調整を試し、再解析してください。境界やシームの多い髪は、多めの配分が必要な場合があります。 |
| **穴・へこみ・亀裂ができる** | 保護が灰色でないことを確認します。**元の表面からのずれの上限** をより小さい正の値にし、境界とシームの保護をオンにしてください。元のメッシュとも比較します。これらの設定は元からある穴を修復するものではありません。 |
| **曲げたときだけ崩れる** | 対象メッシュの黄色の保護アイコンを1回クリックして緑（**弱（Conservative）** 相当の形状・変形保護）にし、必要なら配分を増やします。服が貫通する場合は、同じポーズで素体と服の両方を確認します。 |
| **ビルド後だけテクスチャの細部が崩れる** | 後続のテクスチャ処理も確認します。Meshia は画像を縮小・圧縮しません。その処理を無効にするか、該当テクスチャを保持する設定で比較してください。 |

常に服で隠れている素体には、[AAO Remove Mesh By BlendShape](https://vpm.anatawa12.com/avatar-optimizer/ja/docs/reference/remove-mesh-by-blendshape/) や [MA Shape Changer の Delete モード](https://modular-avatar.nadena.dev/ja/docs/reference/reaction/shape-changer)が使えます。縮小やシェーダーで隠すだけでは三角形は削除されません。衣装切り替えで必要な部分は残してください。MA の削除をアニメーションで切り替える場合、非表示になっても報告される数は減らないことがあります。

### その他のアルゴリズムと C# からの利用

歯車でメッシュごとのアルゴリズムを選ぶか、**詳細設定 → 全メッシュのアルゴリズム** で一覧全体に適用できます。

| アルゴリズム | 用途 |
| --- | --- |
| **FA-QEM** | 初期設定。テクスチャと形状の保護を調整できます。 |
| **Blender デシメート** | Blender 由来の辺の統合による軽量化です。 |
| **Meshia** | 元の Meshia のアルゴリズムと、保持・補間の設定を使います。 |
| **UV Loop Dissolve** | 適したエッジループを削除し、さらに削減が必要な場合は Blender デシメートを使います。 |

Burst と Job System を使った Unity ライブラリとしても利用でき、同期・非同期・一括処理に対応しています。以下の [C# の例](#c-api)と [API ドキュメント](https://drcain1.github.io/Meshia.MeshSimplification/)を参照してください。実装上の設定は [MeshSimplifierOptions](Runtime/MeshSimplifierOptions.cs) と [FaQemOptions](Runtime/FaQemOptions.cs) に定義されています。

---

## C# API

Start from `MeshSimplifierOptions.Default` and provide a separate destination mesh. The report gives the achieved count and explains whether the target was reached or constraints stopped reduction.

`MeshSimplifierOptions.Default` から設定を作り、出力先には別のメッシュを用意します。レポートで実際の出力数と、目標に到達したか、制約により削減が止まったかを確認できます。

```csharp
using MeshiaKai.MeshSimplification;
using UnityEngine;

var options = MeshSimplifierOptions.Default;
var target = new MeshSimplificationTarget
{
    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
    Value = 5000,
};

var simplifiedMesh = new Mesh();
var report = MeshSimplifier.SimplifyWithReport(
    originalMesh, target, options, simplifiedMesh);

Debug.Log($"Triangles: {report.InputTriangleCount} → {report.OutputTriangleCount}; " +
          $"result: {report.FaQemTermination}");
```

The same target works with `Simplify`, `SimplifyAsync`, and `SimplifyBatch` (and `EditorMeshSimplifier` in the Unity Editor when simplifying non-Read/Write meshes). Optional FA-QEM auxiliary inputs (active blendshape weights, per-vertex deviation limits, sampled bent-pose matrices, per-vertex importance weights, and blendshape deformation envelopes via `BlendShapeDeformationData`) can be passed via `FaQemInputs`. Release generated meshes when no longer needed. Avatar-specific automatic protection is resolved by NDMF; direct API callers must configure skinning protection themselves.

同じターゲットを `Simplify`、`SimplifyAsync`、`SimplifyBatch`（Unity エディター上で Read/Write 無効メッシュを扱う場合は `EditorMeshSimplifier`）に渡せます。FA-QEM の補助入力（有効なブレンドシェイプ・頂点ごとの許容誤差上限・サンプル済み曲げポーズ・頂点重要度ウェイト・`BlendShapeDeformationData` による表情ブレンドシェイプ変形エンベロープ）は `FaQemInputs` で渡せます。生成したメッシュが不要になったら解放してください。アバター向けの自動保護は NDMF が判定するため、API から直接使う場合はスキニング保護を設定する必要があります。

## Credits and license / クレジット・ライセンス

Based on Meshia by **Ram.Type-0**, with UV quadric, hair-strand preservation, swinging-bone / pose-aware simplification, inter-layer clipping prevention, seam-group welding, and settings-migration work adapted from [touma-tw's fork](https://github.com/touma-tw/Meshia.MeshSimplification) (MIT, `Copyright (c) 2026 touma-tw`), plus Blender-derived decimation code. This fork is distributed under **GPL-2.0-or-later**. See [LICENSE.md](LICENSE.md), the [Blender attribution](BLENDER_PORT_NOTICE.md), the retained [upstream MIT notice](Licenses/UPSTREAM-MIT.txt), and the retained [touma-tw MIT notice](Licenses/TOUMA-MIT.txt).

**Ram.Type-0** 氏の Meshia を元に、[touma-tw 氏のフォーク](https://github.com/touma-tw/Meshia.MeshSimplification)（MIT、`Copyright (c) 2026 touma-tw`）の UV 評価処理・髪房保護・PhysBone / ポーズ考慮・重ね着貫通防止・シーム溶接・設定移行の仕組みと、Blender 由来の軽量化コードを取り入れています。このフォークの配布ライセンスは **GPL-2.0-or-later** です。詳細は [LICENSE.md](LICENSE.md)、[Blender 帰属表示](BLENDER_PORT_NOTICE.md)、[本家 MIT ライセンス](Licenses/UPSTREAM-MIT.txt)、[touma-tw MIT ライセンス](Licenses/TOUMA-MIT.txt)を参照してください。
