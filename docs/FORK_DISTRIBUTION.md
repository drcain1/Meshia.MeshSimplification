# Meshia Kai distribution

**Meshia Kai** (Japanese: **Meshia 改**) is an independent fork maintained by DrCain, based on Meshia by Ram.Type-0.
It is an alternative continuation, not an official upstream release. Upstream's
future maintenance status is unknown; a gap between releases is not a statement
that the project has been abandoned.

## Identity and compatibility

| Item | Fork |
| --- | --- |
| Display name | Meshia Kai |
| Package ID | `io.github.drcain1.meshia-kai` (legacy 1.0–1.3.x: `io.github.drcain1.meshia.mesh-simplification`) |
| Listing ID | `io.github.drcain1.meshia.repository` |
| First stable version | `1.0.0` |
| Release tags | `meshia-kai-v<package version>` (legacy 1.0–1.3.x & 1.4.0-beta.1–2: `fork-v<package version>`) |
| Feed | `https://drcain1.github.io/Meshia.MeshSimplification/vpm/index.json` |

Versions belong to this fork and do not compete with upstream's `3.x` sequence.
The feed only accepts ZIPs bearing the fork package ID, with matching fork tags
and manifest versions. Normally, published versions remain available. The initial beta was withdrawn because it packaged the superseded baking implementation and private benchmark assumptions; use beta.2 or later.

Starting in 1.4.0, Meshia Kai ships under its own independent package ID (`io.github.drcain1.meshia-kai`), C# namespaces (`MeshiaKai.MeshSimplification.*`), assembly names, and Unity asset GUIDs, with `legacyPackages` removed. **It coexists cleanly alongside Ram.Type-0's original Meshia and legacy Meshia Kai 1.0–1.3.x** while you migrate components in place via the Inspector header button or `Tools > Meshia Kai > Migrate old settings (selected hierarchy)`. Do not leave both old and new simplifier components enabled on the same avatar at build time. Do not add upstream as a dependency or publish fork versions under upstream's package ID.

## Switching an existing project

1. Back up the complete Unity project, including scenes, prefabs, and Packages.
2. Add the fork feed (`https://drcain1.github.io/Meshia.MeshSimplification/vpm/index.json`) and install **Meshia Kai** (`io.github.drcain1.meshia-kai`).
3. Add `https://vpm.anatawa12.com/vpm.json` for the required localization package.
   Avatar integration also needs NDMF; cascading avatar features need Modular
   Avatar. Both are available through `https://vpm.nadena.dev/vpm.json`.
   These integrations remain optional for the core mesh library. LAC and Avatar
   Optimizer remain optional integrations, with no added package dependencies.
4. Starting in `1.4.0`, `io.github.drcain1.meshia-kai` uses independent C# namespaces
   (`MeshiaKai.MeshSimplification.*`), assembly names, and Unity asset GUIDs, so it
   can be installed **side-by-side** alongside Ram.Type-0's upstream Meshia or
   legacy Meshia Kai `1.0–1.3.x` (`io.github.drcain1.meshia.mesh-simplification`)
   without compile or GUID collisions.
5. Reopen Unity and migrate existing components in place via the Inspector header
   migration button or `Tools > Meshia Kai > Migrate old settings (selected hierarchy)`.
   The migration tool copies settings, renderer references, target counts, protection
   options, and Protected Areas with full Undo support, and disables/removes the old
   component so both simplifiers never run on the same avatar at build time.
6. Verify compilation, migrated components on scenes/prefabs, and a representative
   NDMF avatar build. Once every avatar in the project has been migrated, you may
   optionally uninstall the legacy package. Preserve your backup until verification
   passes.

To return to upstream or legacy Meshia Kai `1.3.x`, keep or reinstall that package
and disable or remove the `MeshiaKai` components. Fork-only settings introduced in
`1.4.0` are not understood by upstream. Restore the backup when needed; do not
promise lossless downgrade of fork-created content. Packages that depend on
upstream's ID can coexist with `io.github.drcain1.meshia-kai` without blocking
installation.

## Publication prerequisites

Version `1.0.0` is the first stable source-only release. Check the GitHub Releases
page and feed for availability. Client installation checks remain distinct from
Unity local-package validation. ALCOM and VCC GUI installation have both been
manually validated; VCC replacement and dependency-resolution checks were confirmed
by the maintainer before promoting the tested beta.8 code to stable.

The combined fork source is now offered under GPL-2.0-or-later. `LICENSE.md`
describes that scope; `Licenses/GPL-2.0.txt` supplies the full text,
`Licenses/UPSTREAM-MIT.txt` retains the original upstream Ram.Type-0 MIT notice
unchanged, and `Licenses/TOUMA-MIT.txt` retains the `touma-tw` MIT notice for
components adapted from `touma-tw/Meshia.MeshSimplification`.
`BLENDER_PORT_NOTICE.md` identifies the reference checkout, adaptations, and
Blender attribution. No exception for linking proprietary dependencies is asserted.

Source-only release scope:

- Distribute Meshia's own C# source, assets, and notices; do not bundle Unity,
  VRChat SDK, NDMF, Modular Avatar, or other dependency packages.
- Include the matching source ZIP with the source/build information and provenance
  for the actual package. Package/source content and checksums have been verified.
- Let Unity resolve dependencies and compile the package on the user's computer.
  Both release archives are checked to contain no compiled libraries or executables.
- `distributionReady` is now `true` for this source-only release scope.
  This does not authorize bundling dependencies or shipping compiled binaries.

Stable-release installation checks cover the published feed in VCC and ALCOM.
The maintainer confirmed the final VCC installation/replacement and dependency
checks worked as intended. ALCOM installation, representative NDMF avatar builds,
and a tuned avatar tested in a live VRChat session were also manually validated.
These checks do not imply compatibility with every historical project or avatar.

`release-check` blocks the GitHub release workflow while `distributionReady` is
false. This is a release safeguard, not a legal determination. The packager separately
rejects compiled artifacts. License/attribution requirements still apply to our source.

## Geometry-only release validation

### Original investigation: texture mapping near UV seams

Investigate whether simplification can better preserve texture mapping and shading
in triangles next to UV seams, especially for fine normal-map details. Locking
coincident split vertices protects the seam vertices, but does not guarantee that
mapping across neighbouring triangles remains unchanged as the mesh is reduced.

Original report: an investigation idea, not a confirmed Meshia defect. In that case,
freezing the normal map in LAC and using a 1x divisor resolved the major shading
distortion. A minor discontinuity remained near a suspected UV seam; its cause
has not been isolated from texture processing or the original material/mesh.
The separately reproduced blend-shape shading-offset bug is already fixed in
`1.1.3-beta.1` and should not be treated as proof of this issue's cause.

For further seam investigations, compare Meshia on/off with texture processing, pose,
material, and camera held fixed, and inspect the source/output UVs and textures.
The UV-aware scoring and joint shape/UV optimization shipped in `1.1.3-beta.2`
address texture-mapping preservation, but do not establish the cause of every
seam discontinuity. Isolate any remaining issues before adding further guards.
Use synthetic seam fixtures with fine texture details to check mapping continuity,
normal/tangent behaviour, and the triangle-count and performance tradeoffs.
Any additional protection should be an explicit per-mesh choice with clear
budget implications; exact appearance preservation is not guaranteed.

### Release history

Version `1.5.0` promotes the `1.5.0-beta.1`–`beta.4` feature set (plus final documentation updates and cross-model runtime hardening) to stable, introducing safe `Body` / face-mesh decimation, experimental facial blendshape protection, major FA-QEM open-border / UV / hair / caching improvements, accurate post-cut AAO/MA triangle budgeting, and clearer joint-protection and budget-breakdown UX:

- **Safe Face & Mixed-`Body` Decimation (`Ndmf/Editor/FaceSubmeshDetector.cs`, `Ndmf/Editor/AvatarProtectionPreset.cs`, `Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor*.cs`)**:
  adds fail-closed `FaceSubmeshDetector` with `MeshContentFingerprint` validation and an O(1) single-submesh fast path; auto-masks detected face material slots on mixed face+body/ear/attachment `Body` meshes on fresh setup/Reset without overwriting existing user masks; adds one-click **Protect Face Slots** with Undo that re-enables disabled face-only entries or merges missing slots into existing `MaterialSlots` masks instead of creating duplicates; auto-enables and rebalances eligible excluded FA-QEM face meshes under **Extreme** while skipping redundant experimental facial blendshape locking whenever all detected face material slots are already masked; and preserves tight `Body` skinning tolerances and `Body`/`Hair` budget roles.
- **Experimental Facial BlendShape Protection (`Runtime/BlendShapeDeformationData.cs`, `Ndmf/Editor/FaceBlendShapeProtection.cs`, `Runtime/Jobs/SimplifyJob.FaQem.cs`, `Runtime/FaQemInputs.cs`, `Runtime/MeshSimplifier*.cs`)**:
  adds Burst-compatible **Preserve Facial BlendShapes (Experimental)** using sparse CSR blendshape deltas, a 64-bit bloom fast path, double-precision unfiltered rest-shrunk overlay expansion tightening (including expansion-only payloads), exact full-precision frame deduplication, cumulative drift bounds (covering nonzero barycentric weights and accumulated `RefDrift`), and dynamic active-weight flip-guard validation across up to 8 key shapes (visemes, eyelids, Animator/MA/MMD expressions); retains facial guard-shape orientation checks through safe relaxed fallback (Stage 2a and primary Stage 2b, draining them cleanly in secondary Stage 2b before Stage 2c); filters non-facial clothing/body toggle shapes on combined meshes; and explicitly rejects unsupported low-level `ScheduleSimplify` facial-protection calls with `NotSupportedException` before native allocation.
- **FA-QEM Open-Border, UV, Hair & Replay-Cache Upgrades (`Runtime/Jobs/SimplifyJob.FaQem.cs`, `Runtime/Jobs/SimplifyJob.FaQemUvResearch.cs`, `Runtime/FaQem/FaQemQuadric.cs`, `Runtime/FaQemReplayCache.cs`, `Runtime/ActiveBlendShapeWeights.cs`)**:
  bounds Stage 1 open-border cloth retraction when **Preserve Border Edges** is disabled under `MaxSurfaceDeviation > 0` via perpendicular open-border plane limits, tangent corner anchoring (`< 160°` and non-degree-2 junctions), and conservative enclosing-ball anchor merges; guards displayed active-blendshape face orientation (for any finite nonzero delta) across Stage 1 and safe relaxed stages; unifies UV foldover/mirrored/near-degenerate validation with an exact 6-term Shewchuk `UvSignedArea` fallback, mixed-orientation mirrored star protection, and secondary Stage 2b draining before Stage 2c breaks welded seams; symmetrizes open-boundary curvature quadrics, aligns ordinary placement scoring to rounded `float3` world coordinates, adds exact lower-bound candidate pruning and an incremental boundary swept-area cache, bounds occluded inner-hair surface deviation (`max(D, min(4D, 0.008))`) under **Preserve Hair Strands**, and hardens `MeshContentFingerprint` and `ActiveBlendShapeWeights` hashing against bit-63 sign-flip collisions.
- **Post-Cut AAO/MA Budgeting & Inspector Clarity (`Ndmf/Editor/CutMeshPreparation.cs`, `Ndmf/Editor/MeasuredMeshBudget.cs`, `Ndmf/Editor/Preview/`, `Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor*.cs`, `Editor/MeshSimplifierOptionsDrawer.uxml`, `Editor/Localization/Locales/*.po`, `README.md`, `.github/scripts/vpm.py`, `.github/workflows/release.yml`)**:
  uses validated post-cut source triangle and per-submesh counts across **Adjust**, **Reset**, **Analyze Build**, and rebalancing for Modular Avatar `Mesh Cutter` and AAO `Remove Mesh By BlendShape` cuts; finishes under-budget **Analyze Build** runs cleanly as `"Within budget."` without false capacity warnings; renames the two joint toggles in EN/JA to **Protect skinning weights** (`スキニングウェイトを保護`) vs **Pin Vertices at Joint Bends** (`関節の曲げ部分の頂点を固定`) with matching README/VPM docs; surfaces active `Protected areas` and locked `MaterialSlots` triangle counts in the budget breakdown; and caps extracted draft release notes unconditionally in `release.yml`.

Validation: Unity `2022.3.22f1` (with Burst, AAO `1.9.26`, NDMF `1.11.0`, and Modular Avatar `1.15.1` in `MeshiaGeometryValidation`) compiled with 0 errors and 0 new warnings and passed **737 / 737** Meshia Kai EditMode tests across all 3 test assemblies (`MeshiaKai.MeshSimplification.Runtime.Tests`: **313 / 313**, `MeshiaKai.MeshSimplification.Ndmf.Editor.Tests`: **421 / 421** including **9 / 9** AAO `CutMeshPreparationTests`, `MeshiaKai.MeshSimplification.VisualRegression.Tests`: **3 / 3**; 0 failed, 0 skipped), with EN/JA localization parity (**552 / 552** keys, 0 duplicates), full cross-model GPT-6.3 Astra code reviews (**0 P0 / 0 P1** remaining across the `1.5.0` feature and runtime delta), maintainer live Unity avatar validation, and maintainer live in-game VRChat verification. `python .github/scripts/vpm.py release-check`, `python -m unittest discover -s .github/scripts`, and `git diff --check` passed (**17 / 17** VPM distribution tests). Hosted Unity CI skips Unity test jobs when license credentials are absent; archive provenance and live VPM feed verification remain separate release gates.

Version `1.5.0-beta.4` (pre-release; supersedes `1.5.0-beta.3`) fixes cut-mesh triangle budget accounting so meshes trimmed by Modular Avatar `Mesh Cutter` or AAO `Remove Mesh By BlendShape` participate fairly in `Adjust` and `Analyze Build`, keeps redundant experimental facial blendshape protection off when all detected face material slots are already masked, clarifies the two joint-protection controls in English and Japanese, and surfaces locked `MaterialSlots` triangle counts in the budget breakdown:

- **Post-Cut Source Counting, Budget Fitting & Reserve Accounting (`Ndmf/Editor/CutMeshPreparation.cs`, `Ndmf/Editor/MeasuredMeshBudget.cs`, `Ndmf/Editor/Preview/MeshiaMeshSimplifierPreviewBase.cs`, `Ndmf/Editor/Preview/MeshiaCascadingAvatarMeshSimplifierPreview.cs`, `Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor*.cs`)**:
  uses validated post-cut source triangle counts and per-submesh counts (from exact current builds, live NDMF preview `SourceSubMeshCounts`, compatible cross-option builds guarded by `AvatarState` and `CutPrepared`, or cached `CutMeshPreparation` counts) across `Adjust`, `Reset`, `RebalanceOnEntryEnabled`, `SetQualityAll`, new-entry initialization, and `RefreshSourceTriangleCount` instead of raw uncut mesh counts; clamps over-source targets in `PlanReductionsDetailed`, `FindReductionAsync`, `ApplyAnalyzedBudgetCorrection`, and `WithinBudget` auto-adjust runs so cut meshes participate proportionally in Tier 1 reduction instead of remaining at 100% while squeezing sibling meshes; enforces strict content-fingerprint validation on allocation-mutating actions; and reconciles legacy negative `BuildTriangleReserve` deltas conservatively across `WithinBudget`, `AdjustQualityCore`, and manual `ApplyMeshReductionCore`.
- **Skip Redundant Experimental Facial BlendShape Lock on Fully Face-Masked Meshes & Detector Hardening (`Ndmf/Editor/AvatarProtectionPreset.cs`, `Ndmf/Editor/FaceSubmeshDetector.cs`, `Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor.Entries.cs`)**:
  leaves `PreserveFacialBlendShapes (Experimental)` disabled during preset application, preset detection, initial face configuration, and **Protect Face Slots** whenever all detected face submeshes are already locked by enabled `MaterialSlots` masks (preventing cross-submesh facial/VRCFT shapes from locking unrelated unlocked attachments like animal ears, while retaining manual opt-in); adds `MeshContentFingerprint` cache validation for multi-submesh generated meshes and an O(1) fast path for single-submesh face meshes in `FaceSubmeshDetector.Analyze`.
- **Inspector Clarity & Budget Breakdown Floor Guidance (`Editor/MeshSimplifierOptionsDrawer.uxml`, `Editor/Localization/Locales/en.po`, `Editor/Localization/Locales/ja.po`, `README.md`, `Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor.Guidance.cs`, `.github/workflows/release.yml`)**:
  renames the manual skinning override toggle to **Protect skinning weights** (`スキニングウェイトを保護`) and the FA-QEM vertex-locking toggle to **Pin Vertices at Joint Bends** (`関節の曲げ部分の頂点を固定`) with qualified EN/JA tooltips and matching README descriptions; surfaces active `Protected areas` and exact locked `MaterialSlots` triangle counts (`Protected areas (X/Y material slots, Z tris locked)`) plus actionable review guidance in `DescribeBudgetFloorHints` even when protections are bypassed (falling back safely when any enabled `MaterialSlots` mask is empty or references missing slots); and caps extracted draft release notes unconditionally in `release.yml`.

Validation: Unity `2022.3.22f1` (offline `MeshiaGeometryValidation`, fresh Burst compile) compiled with 0 errors and passed **723 / 723** executed Meshia Kai EditMode tests (`MeshiaKai.MeshSimplification.Runtime.Tests`: **308 / 308**, `MeshiaKai.MeshSimplification.VisualRegression.Tests`: **3 / 3**, `MeshiaKai.MeshSimplification.Ndmf.Editor.Tests`: **412 / 412** executed; 0 failed, `9` AAO-dependent `CutMeshPreparationTests` skipped offline), including new regression tests for over-source `PlanReductionsDetailed` / `FindReductionAsync`, post-cut `Adjust` / `Reset` / `ApplyAnalyzedBudgetCorrection` / `ApplyMeshReductionCore`, `AvatarState` visibility invalidation, silent in-place mesh mutations, post-cut per-submesh material floors across local preparation and live preview, exact-build-before-preview precedence, face-masked preset round-tripping, generated-mesh detector fingerprinting and single-submesh fast path, EN/JA joint-toggle localization (**552 / 552** keys, 0 duplicates), and `MaterialSlots` budget-breakdown floor hints. Cross-model GPT-6.3 Astra code reviews verified all fixes across the post-`beta.2` delta with 0 P0 / 0 P1 issues. `python .github/scripts/vpm.py release-check`, `python -m unittest discover -s .github/scripts`, and `git diff --check` passed (**17 / 17** VPM distribution tests). Hosted Unity CI skips Unity test jobs when license credentials are absent; this is a pre-release and does not claim a live in-game VRChat session on this build.

Version `1.5.0-beta.3` (pre-release; supersedes `1.5.0-beta.2`) hardens Stage 1 open-border corner anchoring and multi-pair disappearing-third validation in FA-QEM, fixes single-`Body` face blendshape/submesh detection and cache edge cases identified during GPT-6.3 Astra code review, improves under-budget wording, and prevents **Protect Face Slots** from creating duplicate `Protected areas` entries:

- **FA-QEM Open-Border Corner Anchors & Enclosing-Ball Merge Parity (`Runtime/Jobs/SimplifyJob.FaQem.cs`)**:
  replaces the open-border tip/short-edge heuristic with dedicated non-seam open-border tangent corner anchoring (`< 160°` corners and non-degree-2 junctions, unpinning straight 4:1 anisotropic cloth hems while protecting obtuse corners from straight-edge weight dilution); upgrades `BoundaryAnchorPos` to a conservative `float4` enclosing ball `(center, radius)` with symmetric merge (`MergeBoundaryAnchorBall`) so merging two anchored corners preserves both bounds; aligns commit order (`MergeHairBoundaryState` before `InheritDiscardedBoundaryThirdVertices`) across seam-group, ordinary/master, and thin-shell follower paths; and aggregates prospective `localMaxDeviation` and disappearing boundary third vertices per final survivor via `ValidateAggregatedBoundaryMerge`.
- **Single-`Body` Face BlendShape Protection & Submesh Detector Hardening (`Ndmf/Editor/FaceBlendShapeProtection.cs`, `Ndmf/Editor/FaceSubmeshDetector.cs`, `Ndmf/Editor/Preview/MeshiaMeshSimplifierPreviewBase.cs`)**:
  switches bone classification to 3-state `BoneRegion` (`Face` / `ConfirmedNonFace` / `Unknown`) so generic face-only rigs with opaque bone names fail closed; replaces raw substring matching with camelCase/delimiter word-token matching (shared by `FaceBlendShapeProtection` and `FaceSubmeshDetector`) so clothing shapes like `SkirtFlip`, `SlipDress`, `HairClip`, and `BeltClipOff` are not false-matched via `"lip"`; wires proxy renderer bone layouts (`boneSourceRenderer`) in preview; adds `MeshContentFingerprint` verification for non-persistent generated meshes; and stores exact sorted `DescriptorFaceShapeIndices` plus resolved mapped/humanoid bones in `FaceSubmeshDetector` cache entries.
- **No Duplicate `MaterialSlots` Masks from `Protect Face Slots` & Clearer Under-Budget Status (`Ndmf/Editor/FaceSubmeshDetector.cs`, `Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor.Entries.cs`, `Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor.Analysis.cs`, `Editor/Localization/Locales/en.po`, `Editor/Localization/Locales/ja.po`)**:
  adds `FaceSubmeshDetector.ApplyFaceMaterialSlotProtection` so clicking **Protect Face Slots** re-enables an existing disabled face-only `MaterialSlots` entry or merges missing face slots into an existing enabled `MaterialSlots` entry (with single-step Undo) instead of appending duplicates, while never silently re-enabling disabled non-face/clothing slots; updates `BuildFitStop.WithinBudget` wording to `"Within budget."` / `"予算内に収まりました。"`.

Validation: Unity `2022.3.22f1` (offline `MeshiaGeometryValidation`, fresh Burst compile) compiled with 0 errors and passed **721 / 721** executed Meshia Kai EditMode tests (`MeshiaKai.MeshSimplification.Runtime.Tests`: **308 / 308**, `MeshiaKai.MeshSimplification.VisualRegression.Tests`: **3 / 3**, `MeshiaKai.MeshSimplification.Ndmf.Editor.Tests`: **410 / 410** executed; 0 failed, `9` AAO-dependent `CutMeshPreparationTests` skipped offline), including new regression tests for obtuse open-border corners, anisotropic cloth hems, chained staircase anchor merges, opaque-bone generic rigs, clothing substring traps, permuted proxy bones, in-place connectivity mutations, descriptor index cache separation, and **Protect Face Slots** mask reuse/Undo. `python .github/scripts/vpm.py release-check`, `python -m unittest discover -s .github/scripts`, and `git diff --check` passed (**17 / 17** VPM distribution tests). Hosted Unity CI skips Unity test jobs when license credentials are absent; this is a pre-release and does not claim a live in-game VRChat session on this build.

Version `1.5.0-beta.2` (pre-release; supersedes `1.5.0-beta.1`) fixes open-border cloth erosion when **Preserve Border Edges** is turned off under `MaxSurfaceDeviation > 0`, removes a false `"Cannot safely fit this budget"` warning when **Analyze Build** is already under budget, and hardens all-in-one single-`Body` avatar face/blendshape protection and cache invalidation:

- **Bounded Open-Border Retraction in FA-QEM (`Runtime/Jobs/SimplifyJob.FaQem.cs`)**:
  enforces perpendicular open-border plane bounds, unweighted corner/tip anchors (`BoundaryAnchorPos`), and discarded third-vertex validation/inheritance (`WillDiscardInvalidBoundaryThirdVertex`, `InheritDiscardedBoundaryThirdVertices`) in Stage 1 whenever `PreserveBorderEdges == false` and `MaxSurfaceDeviation > 0` (`!AllowUnsafeGeometry`), preventing flat cloth hems and collars from eroding inward when a protected material slot raises the floor while still allowing straight open hems to simplify along the edge. Stage 2 relaxed fallback modes remain unchanged when explicitly enabled.
- **Under-Budget `Analyze Build` Fix (`Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor.Analysis.cs`)**:
  fixes `RunBoundedBuildFit` so exhausting upward triangle capacity while `measured <= budget` (for example, an avatar already at 100% original triangles below the target budget) finishes cleanly as `BuildFitStop.WithinBudget` without rolling back or raising a false `NoCapacity` warning.
- **Single-`Body` Face BlendShape, Preset & Cache Hardening (`Ndmf/Editor/FaceBlendShapeProtection.cs`, `Ndmf/Editor/AvatarProtectionPreset.cs`, `Ndmf/Editor/NdmfPlugin.cs`, `Ndmf/Editor/Preview/MeshiaMeshSimplifierPreviewBase.cs`, `Ndmf/Editor/FaceSubmeshDetector.cs`, `Ndmf/Editor/FingerDeviationProtection.cs`)**:
  skips blendshapes whose moving vertices and all incident triangles are 100% locked by `ProtectedAreas` (clearing transient `PreserveFacialBlendShapes` via `ApplyResolved` so the runtime does not synthesize an all-shapes fallback, while keeping animated flip guards active when adjacent triangles remain unlocked); filters non-facial clothing/body toggle blendshapes out of facial protection on combined full-body/mixed meshes; preserves tight `Body` skinning tolerances (`1.0 / 0.15 / 0.05`) under **Aggressive**, `ExtremeMaskedBodyCap` (`0.0015`) under masked **Extreme**, and `Body` budget role weight on anatomical single-`Body` face renderers; and includes MMD membership, protection fingerprints, `Animator.avatar` dirty count, and full `SourceMeshRevision` fields in cache keys.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and passed **727 / 727** Meshia Kai EditMode tests across all 3 test assemblies (`MeshiaKai.MeshSimplification.Runtime.Tests`: **307 / 307**, `MeshiaKai.MeshSimplification.Ndmf.Editor.Tests`: **417 / 417**, `MeshiaKai.MeshSimplification.VisualRegression.Tests`: **3 / 3**; 0 failed, 0 skipped), including new regression tests for open-border cloth erosion, under-budget build fitting, single-`Body` face/blendshape/preset handling, boundary-masked flip guards, and MMD/`SourceMeshRevision` cache invalidation. `python .github/scripts/vpm.py release-check`, `python -m unittest discover -s .github/scripts`, and `git diff --check` passed (**17 / 17** VPM distribution tests). Hosted Unity CI skips Unity test jobs when license credentials are absent; this is a pre-release and does not claim a live in-game VRChat session on this build.

Version `1.5.0-beta.1` (pre-release) adds safe `Body` / face-mesh decimation with experimental facial blendshape protection, active blendshape face-orientation guards, unified UV foldover validation, symmetric open-boundary curvature with faster incremental caching/pruning, bounded inner-hair surface deviation, and welded-seam-preserving below-floor fallback draining:

- **Safe Body (Face Mesh) Decimation & Experimental Facial BlendShape Protection (`Ndmf/Editor/FaceSubmeshDetector.cs`, `Ndmf/Editor/FaceBlendShapeProtection.cs`, `Runtime/BlendShapeDeformationData.cs`, `Runtime/Jobs/SimplifyJob.FaQem.cs`, `Ndmf/Editor/AvatarProtectionPreset.cs`, `MeshiaCascadingAvatarMeshSimplifierEditor*.cs`)**:
  adds fail-closed `FaceSubmeshDetector`, mixed-`Body` `MaterialSlots` auto-masking without clobbering existing user masks, `Hair` budget role handling for face-masked mixed `Body` meshes, and a one-click **Protect Face Slots** action with Undo; adds Burst-compatible **Preserve Facial BlendShapes (Experimental)** (`PreserveFacialBlendShapes`) using sparse CSR blendshape deltas, a 64-bit bloom fast path, rest-shrunk overlay expansion caps, dynamic active-weight flip-guard validation across up to 8 key shapes, lightweight replay cache keys, and an NDMF VRC/Animator/MA/MMD facial shape collector; adds toggle-ON rebalancing respecting protection floors with single-step Undo, **Extreme** preset auto-enable + rebalance for eligible FA-QEM face meshes, `DecimationMaskDrawer` Undo fixes, and EN/JA localization.
- **Active BlendShape Orientation Guard & Unified UV Validation (`Runtime/Jobs/SimplifyJob.FaQem.cs`, `Runtime/Jobs/SimplifyJob.FaQemUvResearch.cs`)**:
  guards displayed active-blendshape face orientation across Stage 1 and safe relaxed Stages 2a/2b without requiring sampled poses; unifies UV foldover and collapse validation across interpolated, joint-UV, seam, follower, and dequeue paths while preserving mirrored and near-degenerate UV islands, using merged surviving-star orientation tracking (`PreserveDegenerateMapping`) so planar-projected/matcap parts simplify cleanly without unfolding zero-area UV rims into foldovers.
- **Symmetric Open-Boundary Curvature, Lower-Bound Pruning & Incremental Boundary Cache (`Runtime/FaQem/FaQemQuadric.cs`, `Runtime/Jobs/SimplifyJob.FaQem.cs`)**:
  symmetrizes open-boundary curvature quadrics across source, displayed, and posed passes to eliminate vertex-numbering bias; adds exact lower-bound candidate pruning before placement/follower validation and an incremental boundary swept-area quadric cache with near-zero cancellation fallback.
- **Bounded Occluded Inner-Hair Deviation & Secondary Welded-Seam Stage 2b Drain (`Runtime/Jobs/SimplifyJob.FaQem.cs`)**:
  bounds occluded inner-hair surface deviation (`max(MaxSurfaceDeviation, min(4x, 0.008))`) under `PreserveHairStrands` so inner hair layers do not drift outward and poke through outer hair shells; adds a secondary Stage 2b drain pass (`SkipInterpolatedUvValidation`, `SkipDisplayedShapeFlipGuard`) before Stage 2c hard relaxation so relaxed below-floor meshes preserve welded seams, rest-pose face orientation, skinning, and finite UVs/displayed positions rather than tearing seams open.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and 0 Meshia Kai warnings and passed **720 / 720** Meshia Kai EditMode tests across all 3 test assemblies (`MeshiaKai.MeshSimplification.Runtime.Tests`: **306 / 306**, `MeshiaKai.MeshSimplification.Ndmf.Editor.Tests`: **411 / 411**, `MeshiaKai.MeshSimplification.VisualRegression.Tests`: **3 / 3**; 0 failed, 0 skipped), including bit-exact Burst vs. Managed parity, regression tests across all new subsystems, empirical 14-avatar NDMF audit (`1.4.3` vs `1.5.0`) on the FA-QEM core changes, EN/JA localization parity (**549 / 549** keys, 0 duplicates/missing), and cross-model GPT-6.3 Astra sign-off on the UV/fallback regression fixes. `python .github/scripts/vpm.py release-check`, `python -m unittest discover -s .github/scripts`, and dry-run `python .github/scripts/vpm.py pack` passed (**17 / 17** VPM distribution tests, 0 leaked test/VisualRegression/binary files). Hosted Unity CI skips Unity test jobs when license credentials are absent; this is a pre-release and does not claim a fresh in-game VRChat session on this build.

Version `1.4.3` is a license and attribution patch release restoring complete MIT copyright notices and pinned commit provenance for components adapted from [touma-tw/Meshia.MeshSimplification](https://github.com/touma-tw/Meshia.MeshSimplification). There are no runtime geometry, Inspector, or NDMF build behavior changes relative to `1.4.2`:

- **Retained MIT license notice (`Licenses/TOUMA-MIT.txt`, `LICENSE.md`, `README.md`, `docs/FORK_DISTRIBUTION.md`, `.github/scripts/test_vpm.py`)**:
  adds `Licenses/TOUMA-MIT.txt` (preserving `Copyright (c) 2025 Ram.Type-0` and `Copyright (c) 2026 touma-tw (fork modifications)` verbatim), expands `LICENSE.md` and English/Japanese `README.md` credits to cover all six areas adapted from `touma-tw/Meshia.MeshSimplification` (UV attribute quadric at `ed01f0b`, hair-strand preservation at `4e8e251`, PhysBone/DynamicBone swinging poses and bent-pose sampling at `29596ac`/`352e7b6`, cross-layer clipping prevention at `c39a5f2`, seam-group welding and open-border separation at `374c3bd`, and settings migration at `7bb60c2`), and enforces packaging of `Licenses/TOUMA-MIT.txt` in `test_vpm.py`.
- **Source file MIT copyright & provenance headers (`HairStrandProtection.cs`, `PerVertexImportanceWeights.cs`, `SimplifyJob.FaQem.cs`, `HumanoidPoseSampler.cs`, `LayerProximityProtection.cs`, `SettingsMigrationTool.cs`, `FaQemSeamGroups.cs`, `FaQemUvQuadric.cs`, `FaQemUvQuadricTests.cs`)**:
  adds explicit `Copyright (c) 2026 touma-tw`, pinned source commit hashes, and `Licenses/TOUMA-MIT.txt` references to every adapted source file, and fixes the repository-name typo in `FaQemUvQuadric.cs`.

Validation: No runtime or Editor C# logic changed relative to `1.4.2` (comments, license files, docs, and the VPM notice assertion only; `1.4.2`'s Unity `2022.3.22f1` **674 / 674** EditMode pass is unchanged, and no fresh Unity Editor run was performed for this docs/license-only patch). `python .github/scripts/vpm.py release-check`, `python -m unittest discover -s .github/scripts`, and `git diff --check` passed (**17 / 17** VPM distribution tests, confirming `Licenses/TOUMA-MIT.txt` and its `.meta` enter every archive). Hosted Unity CI skips Unity test jobs when license credentials are absent; archive provenance and live VPM feed verification remain separate release gates.

Version `1.4.2` is a hardening and parity release addressing cross-model code review findings across FA-QEM topology/replay, hair/pose/finger protections, NDMF preview/build ownership, and VPM release validation:

- **FA-QEM Topology, Replay & Cache Parity (`Runtime/Jobs/SimplifyJob.FaQem.cs`, `Runtime/MeshSimplifier.FaQemReplay.cs`, `Runtime/ActiveBlendShapeWeights.cs`, `Runtime/FaQemReplayCache.cs`, `Runtime/PerVertexImportanceWeights.cs`)**:
  enforces the manifold open-border link guard (`WouldPinchOpenBorder`) through Stage 2c hard fallback for safe callers so interior open-border chords never pinch into non-manifold bow-tie vertices; hashes all blendshape deltas into replay and analysis cache keys whenever seam grouping inspects blendshapes; rebuilds tangents identically on moving welded-seam replay steps (packed into the 32-byte `FaQemReplayStep` flags); tightens non-hair Stage 1 negative UV error tolerance (`-1e-8d`); and reserves a distinct sentinel bucket (`AboveMaxGuardBucket`) for finite importance guard thresholds above `MaxWeight`.
- **Hair Strand, Pose & Finger Protection Accuracy (`Ndmf/Editor/HairStrandProtection.cs`, `Ndmf/Editor/HumanoidPoseSampler.cs`, `Ndmf/Editor/FingerDeviationProtection.cs`, `Ndmf/Editor/AutomaticJointProtection.cs`)**:
  chains `StrandWidthConnectJob` cleanly before `StrandWidthJob`, replaces 5×5 grid sampling with exact double-precision analytical 2D triangle–disk intersection area with projected AABB and radius-scaled noise rejection, uses active-triangle bounds with 5 cm external occluder padding, and expands occluder dependency signatures; makes swinging-chain bending deterministic across component ordering (`CombinedSwingingGraph` with lexicographic endpoint tie-breaking and mirror-hierarchy DFS root order), disposes `HumanPoseHandler` before destroying temporary mirror hierarchies, guards non-finite/zero-scale transforms, fixes `DynamicBone` default root resolution, and preserves transitive Modular Avatar `MergeArmature` reparenting; makes finger segment length calculation translation-invariant, computes per-vertex weighted 3×3 spectral norms across all influencing bones, handles unresolved `Auto`/`AutoDeforming`/`On` skinning policies via `MayApply`, and hashes exact spectral-norm bits, individual finger segment lengths, transform chains, and `MergeArmature` signatures into preview/analysis caches.
- **Unified Deepest-Scope Cascading Ownership, Preview Lifetimes & Tooling (`Ndmf/Editor/CutMeshPreparation.cs`, `Ndmf/Editor/NdmfPlugin.cs`, `Ndmf/Editor/LayerProximityProtection.cs`, `Ndmf/Editor/Preview/`, `Ndmf/Runtime/MeshiaCascadingAvatarMeshSimplifier.cs`, `Editor/MeshSimplifierOptionsDrawer.cs`, `.github/scripts/vpm.py`)**:
  unifies standalone-first and deepest-scope-first Cascading ownership across NDMF builds, sibling cut config resolution, layer-proximity obstacle collection, analysis, and both grouped and ungrouped preview paths; skips disabled siblings cleanly without throwing while preserving standalone disabled-component refresh behavior; defers preview `Prepared.Dispose()` via an `activeReplays` reference count, skips heavy protections on unsupported masked no-ops, and snapshots protection toggles when publishing preview measurements; initializes mixed-version `FaQemOptions` cleanly during multi-object Inspector editing; and restricts legacy `fork-v` tags on `io.github.drcain1.meshia-kai` strictly to historical `1.4.0-beta.1`/`1.4.0-beta.2` releases.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and passed **674 / 674** Meshia Kai EditMode tests across all 3 test assemblies (`MeshiaKai.MeshSimplification.Runtime.Tests`: **267 / 267**, `MeshiaKai.MeshSimplification.Ndmf.Editor.Tests`: **404 / 404**, `MeshiaKai.MeshSimplification.VisualRegression.Tests`: **3 / 3**; 0 failed, 0 skipped), with bit-exact Burst vs. Managed parity (`0.00` max vertex diff across Stage 1 and Stage 2 fallback), EN/JA localization parity (**541 / 541** keys, 0 duplicates/missing), 6-slice cross-model GPT-6.3 Astra sign-off (**0 P0 / 0 P1** remaining), and maintainer live Unity verification. `python .github/scripts/vpm.py validate`, `python .github/scripts/vpm.py release-check`, and **17 / 17** VPM distribution tests passed. Hosted Unity CI skips Unity test jobs when license credentials are absent; archive provenance and live VPM feed verification remain separate release gates.

Version `1.4.1` adds automatic per-vertex surface deviation protection for humanoid fingers and fingertips inside large full-body meshes so slender fingers stay smooth and rounded without tightening tolerances on the rest of the body:

- **Automatic Per-Vertex Finger Deviation Protection (`Ndmf/Editor/FingerDeviationProtection.cs`, `Runtime/PerVertexDeviationLimits.cs`, `NdmfPlugin.cs`, `Preview`, `Analysis`, `Guidance`)**:
  computes scale-adaptive, rotation/translation-invariant world-space deviation caps (~`0.25 mm`, clamped `0.05–0.40 mm` from median humanoid finger segment length, quantized to `0.01 mm` for replay-cache stability) on humanoid finger-weighted vertices (including Modular Avatar `Merge Armature` merged bones and non-Read/Write meshes), and combines them via `PerVertexDeviationLimits.CombineMin` with `AvoidLayerClipping` across NDMF Build, NDMF Preview, and Analyze Build. Respects `DisableProtections`/`AllowUnsafeGeometry`, disabled skinning protection, `MaxSurfaceDeviation == 0`, and `PreserveHairStrands`, and skips long-sleeve garments with small proximal cuff overlap.

Validation: Unity `2022.3.22f1` compiled with 0 errors and 0 warnings across modified/new files and passed **68 / 68** targeted EditMode tests in `MeshiaGeometryValidation` (`FingerDeviationProtectionTests`: **5 / 5**, `FaQemPerVertexDeviationTests`: **7 / 7**, `AvatarProtectionPresetTests`: **39 / 39**, `SettingsMigrationTests`: **9 / 9**, `FaQemHairStrandAndFallbackTests`: **8 / 8**; 0 failed, 0 skipped). `python .github/scripts/vpm.py release-check` and **17 / 17** VPM distribution tests passed. Hosted Unity CI skips Unity test jobs when license credentials are absent; archive provenance and live VPM feed verification remain separate release gates.

Version `1.4.0` is the first stable release under the independent `io.github.drcain1.meshia-kai` package ID and `meshia-kai-v<version>` release tag prefix (paired with the legacy `1.3.9` Compatibility Bridge on `io.github.drcain1.meshia.mesh-simplification`), promoting the tested `1.4.0-beta.3` feature set to stable:

- **Independent Package Identity, Side-by-Side Coexistence & Migration Tool**: ships under `io.github.drcain1.meshia-kai`, `MeshiaKai.*` namespaces/assemblies, and independent Unity GUIDs so it coexists cleanly alongside Ram.Type-0's upstream Meshia and legacy Meshia Kai `1.0–1.3.x` (including the one-click `1.3.9` Compatibility Bridge auto-upgrade); includes the Undo-capable Inspector & `Tools > Meshia Kai > Migrate old settings (selected hierarchy)` tool, build-time conflict warnings, Cascading component enable toggle, and automatic folding of disabled prefab-owned legacy components after migration.
- **Hair Strand Preservation (`PreserveHairStrands`) & Three-Stage Safe Below-Floor FA-QEM Fallback**: automatically protects visible thin outer hair strands via multi-view depth visibility, local geodesic strand width, PhysBone/DynamicBone swing poses, and strand-break deferral while simplifying occluded inner locks first; replaces abrupt below-floor relaxation with staged fallback (`Stage 2a`/`2b`/`2c`), amber `!` indicators, and one-click **Restore to protection floor** while keeping Auto Adjust strictly at or above `ProtectedFloorCount`.
- **FA-QEM Geometry, Deformation & Avatar Budget Enhancements**: adds non-Read/Write Editor mesh support, role-weighted Auto Adjust budgeting, synchronized UV/normal seam-group collapse with true-border separation, active non-zero rest blendshape awareness, cross-layer proximity deviation caps (`AvoidLayerClipping`), sampled bent-pose QEM (`PoseAwareJointSimplification`), thin-shell wall-crossing & solidified-rim guards, lossless protection shield cycling, inactive toggleable renderer discovery hints, and an automated visual regression harness (excluded from VPM package ZIPs).

Validation: Promotes the verified `1.4.0-beta.3` codebase (Unity `2022.3.22f1` with Burst enabled: 0 errors, 0 warnings; **656 / 656** Meshia Kai EditMode tests — Runtime **261 / 261**, NDMF Editor **392 / 392**, VisualRegression **3 / 3**; **1,133 / 1,133** full-project EditMode tests, 0 failed, 0 skipped; EN/JA **541 / 541** keys with 0 duplicates/missing; cross-model GPT-6.3 Astra audits with 0 remaining P0/P1 findings; local ALCOM `1.3.8 → 1.3.9 → 1.4.0` upgrade verification with 0 errors / 0 missing scripts) with maintainer live in-game VRChat verification completed on `1.4.0-beta.3` prior to cutting `1.4.0` stable. `python .github/scripts/vpm.py release-check` and **17 / 17** VPM distribution tests passed. Hosted Unity CI skips Unity test jobs when license credentials are absent; archive provenance and live VPM feed verification remain separate release gates.

Version `1.4.0-beta.3` (pre-release; supersedes `1.4.0-beta.2`; first release using the `meshia-kai-v<version>` tag prefix while retaining `fork-v<version>` compatibility for historical releases) adds dedicated hair-strand preservation (`PreserveHairStrands`), overhauls below-floor FA-QEM fallback to eliminate starburst hubs and seam cracks on high-border meshes, supports disabling the Cascading component cleanly in the Inspector, and folds disabled prefab-owned legacy components after migration:

- **Hair Strand Preservation (`PreserveHairStrands`, `Runtime/PerVertexImportanceWeights.cs`, `Ndmf/Editor/HairStrandProtection.cs`, `Ndmf/Editor/HumanoidPoseSampler.cs`)**:
  automatically enabled for detected `Hair` meshes under all three presets (`Conservative`, `Aggressive`, `Extreme`) and exposed as a localized EN/JA toggle in **Mesh Simplifier Options**. Computes Burst multi-view depth visibility (skipping transparent, VFX, and `Cull Front` inverted-hull sibling submeshes) combined with local geodesic strand width so occluded inner locks simplify before thin visible outer strands; pairs visibility/width weighting with swinging `VRCPhysBone`/`DynamicBone` curl poses (including Modular Avatar `MergeArmature` mirror reparenting, isolated `swingingOnly` sampling, single-bone `endpointPosition`, and `DynamicBone.m_Roots`), sharp-crease & double-sided hair-card seam welding, scale-matched perpendicular open-border & pointed-tip quadrics (`HairBoundaryWeights`), and strand-break deferral (`WouldBreakStrand`) so bangs, ahoge, ear tufts, braids, and strand tips hold their silhouette without dropping Extreme hair floors into forehead holes.
- **Three-Stage Safe Below-Floor FA-QEM Fallback (`Runtime/Jobs/SimplifyJob.FaQem.cs`, `Runtime/FaQem/FaQemSeamGroups.cs`)**:
  replaces abrupt below-floor relaxation with Stage 2a (soft relax with welded sharp-crease/fold seam collapse, strand-tip anchors, and hub-valence cap while true open borders stay locked), Stage 2b (safe open-border + welded-seam collapse keeping non-inverting face normals, perpendicular border planes, and deferred strand-break draining), and Stage 2c (last-resort hard relax honoring explicit Protected Areas, visibility boundaries, and manifold link conditions), eliminating interior starburst convergence hubs and seam cracks below the protection floor.
- **Adversarial Review Hardening & Parity (`MeshSimplifier.FaQemCounts.cs`, `Preview`, `Analysis`, `Guidance`)**:
  loads blendshapes during count/replay measurement when seam grouping can run for bit-exact `Simplify`/`MeasureFaQemCounts`/`PrepareFaQemReplayAsync` parity on diverging-delta seams, guards multi-pair seam-group collapses against discarding shared explicitly protected vertices, preserves antiparallel back-to-back hair-card outer borders, hardens `HairStrandProtection` Burst bounds/NaN safety and job completion, and aligns `TryGetOrCreateEditableMeshCore`, NDMF Preview `ComputeContext` observation/`CanReuse`, and Preview-off hair-occluder cache invalidation.
- **Cascading Enable Toggle, Migration Inspector Folding & Release Tag Prefix (`MeshiaCascadingAvatarMeshSimplifier.cs`, `SettingsMigrationTool.cs`, `.github/vpm.json`)**:
  exposes the Inspector enable checkbox on `MeshiaCascadingAvatarMeshSimplifier` and stops preview/build activity when disabled, collapses disabled prefab-owned legacy components while expanding migrated Meshia Kai components after migration, and adopts the `meshia-kai-v<version>` release tag prefix while keeping `fork-v<version>` valid for historical releases.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and 0 warnings and passed **656 / 656** Meshia Kai EditMode tests across all 3 test assemblies (`MeshiaKai.MeshSimplification.Runtime.Tests`: **261 / 261**, `MeshiaKai.MeshSimplification.Ndmf.Editor.Tests`: **392 / 392**, `MeshiaKai.MeshSimplification.VisualRegression.Tests`: **3 / 3**; **1,133 / 1,133** full-project EditMode tests, 0 failed, 0 skipped), including bit-exact Burst vs. Managed parity on hair meshes, adversarial regression tests, and visual verification on `Shinano_MeltyGarden` under Conservative / Aggressive / Extreme (`69,542 / 140,468` tris at Extreme with 0 forehead holes and `25.02 dB` front / `26.93 dB` back 3/4 PSNR). EN/JA localization verified **541 / 541** keys with 0 duplicates and 0 missing entries. `python -m unittest` passed **17 / 17** VPM distribution tests, and `vpm.py release-check` passed cleanly. Hosted Unity CI skips Unity test jobs when license credentials are absent; this is a pre-release and does not claim a fresh in-game VRChat run.

Version `1.4.0-beta.2` (pre-release; supersedes `1.4.0-beta.1`) introduces independent VPM package identity and side-by-side coexistence, non-Read/Write Editor mesh support, role-weighted Auto Adjust budgeting, synchronized seam-group collapse, active rest blendshape awareness, cross-layer proximity deviation caps, sampled bent-pose FA-QEM joint simplification, thin-shell wall-crossing & solidified-rim guards, lossless protection shield cycling with manual below-floor FA-QEM fallback, inactive toggleable renderer discovery hints, and an automated visual regression harness:

- **Automated Visual Regression Harness (`Editor/Tests/VisualRegression/`)**:
  9 deterministic code-generated synthetic fixtures (split UV seams, mirrored/tiled UV patches, double-walled skirts, nested layers at 0.5/2.0/5.0 mm, skinned bendable tube with active blendshape, small eyelet ring, and open strap tip) with isolated offscreen preview rendering, baseline metrics (`baseline-1.3.8.json`), and automatic exclusion from VPM release archives (`vpm.py`).
- **Independent Package ID, Side-by-Side Coexistence & Migration Tool (`package.json`, `*.asmdef`, `Ndmf/Editor/SettingsMigrationTool.cs`)**:
  migrated to `io.github.drcain1.meshia-kai`, `MeshiaKai.*` namespaces/assemblies, and regenerated `.meta` GUIDs (0 collisions against `1.3.8`); removed `legacyPackages` so Meshia Kai coexists cleanly alongside Ram.Type-0 Meshia and legacy Meshia Kai `1.0–1.3.x`; added live Undo-capable `SettingsMigrationTool` and build-time coexistence conflict warnings.
- **Non-Read/Write Mesh Support in Unity Editor (`Runtime/MeshDataHelpers.cs`, `Editor/EditorMeshSimplifier.cs`)**:
  uses `MeshUtility.AcquireReadOnlyMeshData` across Editor, NDMF, preview, mask, and AAO estimator paths so meshes imported with `Read/Write Enabled = false` simplify directly with full skinning and blendshape preservation.
- **Role-Weighted Auto Adjust Budget Distribution (`AvatarProtectionPreset.cs`, `MeasuredMeshBudget.cs`, `OutputEdit.cs`)**:
  weights triangle budget allocation across detected avatar roles (Face, Hands, Body, Hair, PhysBone clothing, Limb clothing, Clothing, Rigid accessory) with localized priority tooltips in **Find ways to reduce**.
- **Synchronized Seam-Group Collapse & True-Border Separation (`Runtime/FaQem/FaQemSeamGroups.cs`, `FaQemOptions.AllowWeldedSeamCollapse`)**:
  collapses coincident split UV/normal seam partners atomically (`PairedWithNext` replay chains) without opening cracks while keeping true open borders, 90° solidified cloth rims/creases, cross-submesh/material boundaries, partial coincident clusters, and sharp UV/3D seam corners locked and guarded against UV foldover and vertex-normal inversion (P0a `SplitSeamCylinder @15%` SurfRMS -8.1%, `MirroredTiledUvPatch @15%` SurfRMS -13.0%).
- **Active Non-Zero Rest BlendShape Awareness (`Runtime/ActiveBlendShapeWeights.cs`, `Runtime/FaQemInputs.cs`, `SimplifyJob.FaQem.cs`)**:
  evaluates Burst displayed-shape quadrics alongside rest quadrics for active non-zero blendshapes on the renderer, with piecewise-linear multi-frame interpolation, name-based remapping across cut meshes, and full cache/preview/build/replay parity (P0a `SkinnedBendableTube` `SlimFit=100% @30%`: `BlendShapeRms` -16.3%, `ActiveBlendShapeNormal` mean px -6.1%). Also converted `FaQemReplayCache.Key` and `AnalysisBuildSession.OutputKey` to immutable reference types to eliminate large struct stack copies.
- **Cross-Layer Proximity Deviation Caps (`Runtime/PerVertexDeviationLimits.cs`, `Ndmf/Editor/LayerProximityProtection.cs`, `AvoidLayerClipping`)**:
  computes pure-math world-space inter-layer gaps (zero `GameObject`s, zero `BakeMesh`, works on non-Read/Write meshes) and enforces quantized per-vertex tolerances in `FaQemSurfaceEnvelope` for neighboring active layers within 3 mm (excluding `Hair` renderers and `DisableProtections`/`AllowUnsafeGeometry` hidden proxies so layered outfits keep tight poke-through prevention without inflating the triangle floor; P0a `NestedLayers_0_5mm @30%`: poke-through pixels -82.2% front / -78.6% oblique, `SurfaceRms` -75.0%; `NestedLayers_2_0mm @30%`: `SurfaceRms` -40.9%, 0 poke-through px).
- **Sampled Bent-Pose QEM (`Runtime/SampledPoseData.cs`, `Ndmf/Editor/HumanoidPoseSampler.cs`, `PoseAwareJointSimplification`)**:
  samples 2 representative bent humanoid poses via a hidden skeleton mirror (with hierarchy-change suppression, MA `MergeArmature` resolution, and zero-overhead single-bone rigid skip), blending Burst bent-pose quadrics and a bent-pose normal inversion guard (`WillFaQemPoseFlip`) into FA-QEM (P0a `SkinnedBendableTube`: `AvatarInitial @50%/30%/15%` `PoseRms` -59.8% / -64.4% / -59.9% and `BentPoseNormal` px -73.5% / -69.6% / -6.2%; `Conservative` `PoseRms` -23.0% / `BentPoseNormal` -35.7%; `Extreme` `PoseRms` -27% to -43% / `BentPoseNormal` -11% to -52%; bit-exact Burst vs Managed parity).
- **Thin-Shell Wall-Crossing & Solidified-Rim Guards (`Runtime/FaQem/FaQemThinShellPairs.cs`, `Runtime/FaQem/FaQemSurfaceEnvelope.cs`, `Runtime/Jobs/SimplifyJob.FaQem.cs`)**:
  rejects paired Master/Follower collapses that invert or steeply shear opposite-wall separation (`dot(Follower - Master, -MasterNormal)` and cosine margin) or introduce 3D intersections across unmatched paired triangulations (e.g. flipped quad diagonals), relaxes topological skin-weight propagation (`0.85`) while keeping strict seed tolerance (`0.35`) to eliminate interior PhysBone-gradient pinholes, and bounds 1-ring unpaired solidified-rim/UV-seam fringe vertices (using scale-invariant thresholds, multi-cell spatial search, pinned-collapse 1-ring refresh, and source-wall provenance in `ContainsFacingInwardLimit` with `0.48×` wall thickness and deterministic tie-breaking) so double-walled ruffles simplify cleanly with zero back-wall poke-through slits and zero 70k budget regression.
- **Lossless Protection Shield Cycling & Manual Below-Floor Two-Stage FA-QEM Fallback (`Runtime/FaQemOptions.cs`, `Runtime/Jobs/SimplifyJob.FaQem.cs`, `Ndmf/Editor/MeshiaCascadingAvatarMeshSimplifierEditor.Entries.cs`, `OutputEdit.cs`, `MeasuredMeshBudget.cs`)**:
  preserves custom or preset tolerances (e.g., Extreme / Aggressive) across full per-mesh protection shield cycles (`Green → Gray → Yellow → Green` and `Yellow → Green → Gray → Yellow`) via a hash-validated hidden cycle backup while keeping the documented 1-click `Yellow → Green` Conservative promotion and invalidating automatically on mid-cycle cog-menu edits; allows manual slider/field targets on protected FA-QEM meshes to push below `ProtectedFloorCount` via two-stage relaxation (Stage 2a soft relax retains borders, UV/attribute seams, paired thin-shell separation, non-inverting normals, and skinning penalty ordering; Stage 2b hard relax releases remaining geometry guards while still honoring explicit Protected Areas, visibility boundaries, and manifold link conditions) with a persistent amber `!` row marker, a focused warning popup offering one-click **Restore to protection floor** (with single-step Undo, hiding the reduction controls when at or below the floor and clamping normal default reductions to safe room above the floor), and an NDMF build warning — auto-clearing when dragged back to/above the floor, reset, or preset-applied, while Auto Adjust strictly stops at `ProtectedFloorCount`.
- **Selective P6 Polish (`MeshiaCascadingAvatarMeshSimplifierEditor.Guidance.cs`)**:
  added non-destructive **Inactive toggleable meshes (not in Meshia)** hints in **Find ways to reduce** for inactive renderers referenced by MA `ObjectToggle` or VRCFury (excluding `EditorOnly`, `DeleteDuringUpload`, and unreferenced backups); evaluated and intentionally deferred `RemoveMeshInBox`/`RemoveMeshByMask` pre-cutting (non-closed boundaries risk count drift) and small-part triangle floors (P0a `SmallEyeletRing` already retains 48–72% of eyelet triangles at 50%/30% and 80–228 tris at 15% under FA-QEM inverse-area weighting).

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and 0 warnings (including `CS8656` readonly cleanup on `PredictFaQemMergedUv` / `PreservedVertexPredicator`) in `Meshia_Test` and passed **641 / 641** Meshia Kai EditMode tests across all 3 test assemblies (`MeshiaKai.MeshSimplification.Runtime.Tests`: **253 / 253**, `MeshiaKai.MeshSimplification.Ndmf.Editor.Tests`: **385 / 385**, `MeshiaKai.MeshSimplification.VisualRegression.Tests`: **3 / 3**; **1,118 / 1,118** full-project EditMode tests, 0 failed, 0 skipped), including bit-exact Burst vs. Managed parity checks, post-review hardening fixes verified by cross-model GPT-6.3 Astra audits (0 remaining P0/P1 findings), live local ALCOM upgrade verification (`1.3.8 → 1.3.9 compatibility bridge → 1.4.0` in `Meshia_New_Install` with 0 errors / 0 missing scripts), and real-avatar 70k PC Medium verification on `Shinano_MeltyGarden` and `rurune_kaihen` under both `AllowWeldedSeamCollapse = false` and `true`. EN/JA localization verified **540 / 540** keys with 0 duplicates and 0 missing entries. `python -m unittest` passed **16 / 16** VPM distribution tests, and `vpm.py release-check` + `vpm.py pack` passed with 0 leaked test/VisualRegression/binary payloads in the packaged VPM ZIP.

Version `1.3.8` fixes an infinite NDMF preview rebuild / "Updating preview"
flicker loop introduced in `1.3.7` on avatars using Modular Avatar
`Merge Armature` with NDMF Preview enabled.

- **Stop clearing `AutomaticJointProtection` mappings on unrelated
  `EditorApplication.hierarchyChanged` (`DecimationMasks.cs`)**: splits
  `OnHierarchyChanged()` from `DecimationMasks.Clear()` so proxy GameObject
  churn inside NDMF's hidden preview scene no longer invokes
  `AutomaticJointProtection.ClearMappings()` and repeatedly invalidates live
  `MeshiaCascadingAvatarMeshSimplifierPreview` nodes. `AutomaticJointProtection`
  continues to track real avatar hierarchies via NDMF's `ObjectWatcher` (which
  ignores preview scenes) and synchronous `MergeSignature` validation, while
  explicit `Clear()`, `Undo.undoRedoPerformed`, and
  `EditorApplication.projectChanged` still clear cached mappings.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and 0
warnings across both `Meshia_Test` and `Luchika`. Passed **352 / 353**
`Meshia.MeshSimplification.Ndmf.Editor.Tests` (including new regression test
`ShouldNotInvalidateClothingBoneMappingOnUnrelatedHierarchyChanges`; the sole
failure is the pre-existing unfocused-window pixel-click test
`DecimationMaskTests.ShouldPersistMaskCheckboxClicksAndUndo`), with
`Meshia.MeshSimplification.Runtime.Tests` unchanged from `1.3.7` (**205 / 205**).
Live-verified in `Luchika` (`LuchikaScene`) across repeated `SceneView` renders
with `AutomaticJointProtection.Mappings`'s `ComputeContext` remaining valid and
0 repeated `ProxyPipeline` rebuilds. `vpm.py release-check` and all **14 / 14**
distribution tests passed. Hosted Unity CI skips Unity tests when license
credentials are absent; published archive and VPM feed verification remain
separate release gates.

Version `1.3.7` adds **Bone weights** mode to **Protected areas** (with a
searchable hierarchy picker, Hierarchy drag-and-drop, Scene-view eyedropper, and
Modular Avatar `Merge Armature` parity), replaces the tall 55-checkbox humanoid
bone foldouts with a compact searchable grouped picker, and highlights
**Analyze Build** whenever build analysis is missing or out of date.

- **Bone-weight Protected areas (`DecimationMask.cs`, `DecimationMasks.cs`,
  `DecimationMaskDrawer.cs`, `AutomaticJointProtection.cs`, `NdmfPlugin.cs`)**:
  adds `BoneWeights` mode alongside Painted texture, BlendShape, and Material
  slots. Supports **Selected bones** (searchable hierarchy picker with
  **Weighted only** filtering, Hierarchy drag-and-drop, and **Pick in Scene**
  eyedropper with live floating bone feedback) and **Name filter**
  (comma-separated substrings or `*`/`?` wildcards), **Include child bones**
  descendant expansion, combined **Min weight** thresholding across matched
  bones, optional geodesic **Expand area (mm)**, coincident seam vertex
  protection, fail-safe handling for empty/missing/unresolvable bone selections
  and malformed skin weights, and Modular Avatar `Merge Armature` parity across
  Editor preview, Scene overlay, and NDMF builds (via a transactional
  `BuildPhase.Resolving` bone snapshot with per-merge exception isolation,
  transitive chained-merge failure checks, and live merge-signature cache
  validation).
- **Compact searchable Humanoid bone picker
  (`MeshiaCascadingAvatarMeshSimplifierEditor.Entries.cs`,
  `MeshiaCascadingAvatarMeshSimplifierRendererEntryEditor.uxml`)**: replaces the
  55-checkbox `HumanBodyBones` foldouts for both **Joint Protection Bones** and
  **Preserve Border Edges Bones** with a single summary row (`Select...` +
  `Clear`) and a grouped searchable popup (`Torso & Head`, `Arms`, `Legs`,
  `Left Fingers`, `Right Fingers`) with quick-select presets (`Default joints`,
  `Hands & fingers`, `Limbs`, `All`, `None`), full Undo/Redo support, and
  narrow/Japanese layout support.
- **Analyze Build CTA highlight & preview/mask hardening
  (`MeshiaCascadingAvatarMeshSimplifierEditor.Guidance.cs`,
  `MeshiaCascadingAvatarMeshSimplifierEditor.Analysis.cs`,
  `MeshiaCascadingAvatarMeshSimplifierPreview.cs`, `en.po`, `ja.po`)**: adds a
  subtle warm-amber border and accent highlight on **Analyze Build** whenever
  build analysis is missing, out of date (such as after switching protection
  presets), or failed, staying visually distinct from the active blue preset
  button; hardens preview active/enabled filtering, synchronous
  `MeshContentFingerprint` cache invalidation for in-place `SetBoneWeights`
  edits, and EN/JA localization coverage.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and 0
warnings and passed **556 / 557** Meshia EditMode tests in `Meshia_Test`
(`Meshia.MeshSimplification.Runtime.Tests`: **205 / 205**,
`Meshia.MeshSimplification.Ndmf.Editor.Tests`: **351 / 352**, 0 skipped; the
sole failure is the pre-existing unfocused-window pixel-click test
`DecimationMaskTests.ShouldPersistMaskCheckboxClicksAndUndo` while the Unity
Editor window is unfocused). Localization checks passed with 0 missing EN/JA
keys, and live bone-picker verification passed across all 296
`SkinnedMeshRenderer`s in `Meshia_Test`. `vpm.py release-check` and all
**14 / 14** distribution tests passed. Hosted Unity CI skips Unity tests when
license credentials are absent; published archive and VPM feed verification
remain separate release gates.

Version `1.3.6` fixes false build-analysis and live-preview cache invalidation
on non-persistent / `HideAndDontSave` scene meshes (such as morph-tool meshes
like `EreMorphVRChat`), and hardens live preview cache ownership, in-place
mutation detection, and build/inspector cache lifecycle guards.

- **Content-verified `SourceMeshRevision` epochs for non-persistent meshes
  (`MeasuredMeshBudget.cs`)**: replaces raw `EditorUtility.GetDirtyCount`
  comparisons on readable non-persistent / `HideAndDontSave` meshes with a
  content-verified epoch (`ResolveDirtyRevision`) while keeping O(1) warm checks
  on unchanged dirty counts; prevents benign `Object.Instantiate` dirty-count
  bumps during **Analyze Build** from falsely flagging freshly analyzed builds
  as out of date or hiding cached preview triangle counts, while still catching
  real geometry, skinning, bindpose, and blendshape mutations.
- **Live preview cache ownership, proxy revision & async staleness guards
  (`MeshiaMeshSimplifierPreviewBase.cs`,
  `MeshiaCascadingAvatarMeshSimplifierPreview.cs`)**: tracks owning preview
  nodes and content fingerprints in `TriangleCountCache`, verifies proxy mesh
  revisions in `IsCurrent`, cancels stale `MeasureProfileAsync` completions on
  disposal or source mutation, and increments publication versions on slider
  measurement updates so rapid rebinds never overwrite or clear a newer preview
  node's cache.
- **Analyze Build, `CutMeshPreparation`, and Inspector lifecycle hardening
  (`MeasuredMeshBudget.cs`, `CutMeshPreparation.cs`,
  `MeshiaCascadingAvatarMeshSimplifierEditor*.cs`)**: cancels pending slider
  edits and clears stale `CutMeshPreparation` counts when starting
  `AnalyzeNdmfBuild`, guards `sourceCopy` ownership against mid-loop exceptions,
  adds content-fingerprint checking and per-renderer invalidation to
  `CutMeshPreparation`, removes stale `MeasuredMeshResponse` entries via
  `InvalidateResponse` / `HasStaleSourceContent`, and null-guards inspector row
  controls and queued-edit lifecycle checks across rebuilds.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and
passed **520 / 522** non-skipped Meshia EditMode tests in headless batchmode
with graphics enabled (`Meshia.MeshSimplification.Runtime.Tests`: **205 / 205**,
`Meshia.MeshSimplification.Ndmf.Editor.Tests`: **315 / 317** including
**118 / 118** `MeasuredMeshBudgetTests`; 9 optional AAO tests skipped without
AAO installed; 2 `-batchmode` EditorWindow sizing/input tests verified in the
interactive Unity Editor where all 531 Meshia EditMode tests ran with 0
assertion failures and 8/8 non-Undo AAO `CutMeshPreparationTests` passed, with
Undo tests affected only by an unrelated VRCSDK `VRCExpressionsMenuEditor`
inspector NRE in that scene). Live-verified on a multi-outfit VRChat avatar with
an `EreMorphVRChat` `HideAndDontSave` mesh (`Analyze Build`, live preview counts,
and NDMF PC Medium build with 0 fatal errors / 0 warnings). `vpm.py
release-check` and all **14 / 14** distribution tests passed. Hosted Unity CI
skips Unity tests when license credentials are absent; published archive and
VPM feed verification remain separate release gates.

Version `1.3.5` hardens FA-QEM simplification/replay caching, closes stale
in-place mesh edit gaps across build caches and live NDMF previews, deduplicates
geometry hashing during slider edits so large meshes stay responsive, and fixes
inspector polling, entry-reordering, and preset-classification edge cases.

- **Runtime FA-QEM & replay cache hardening (`SimplifyJob.FaQem.cs`,
  `FaQemReplayCache.cs`, `MeshSimplifierOptions.cs`)**: fixes FA-QEM
  vertex-link hashing and collapse triangle tracking, and hardens replay cache
  invalidation when geometry or options change.
- **In-place source mesh validation across build, cut, on-demand, and live
  preview caches (`MeasuredMeshBudget.cs`, `CutMeshPreparation.cs`,
  `MeshiaMeshSimplifierPreviewBase.cs`,
  `MeshiaCascadingAvatarMeshSimplifierPreview.cs`,
  `MeshiaCascadingAvatarMeshSimplifierEditor*.cs`)**: captures uncut scene mesh
  revisions (`SourceMeshRevision`) and content fingerprints across build
  measurements, on-demand responses, `CutMeshPreparation`, live preview nodes,
  and `TriangleCountCache`; rejects and clears stale measurements immediately on
  in-place topology or silent vertex edits (even without Undo or `SetDirty`)
  while preserving legitimate upstream cut counts and slider editability during
  protection-only cycles.
- **Deduplicated geometry fingerprinting & faster inspector responsiveness
  (`MeasuredMeshBudget.cs`, `MeshiaCascadingAvatarMeshSimplifierEditor*.cs`,
  `NdmfPlugin.cs`)**: reuses one content fingerprint per slider queue and per
  synchronous multi-trial search, uses O(1) revision checks during
  `estimateRunning` retries and `FindOutputTargetAsync` trials, and revalidates
  the fingerprint once before commit after genuine async suspensions (reducing
  multi-trial slider edits on large meshes from dozens of full-mesh hashes to
  1-2); caches avatar hierarchy and preset detection to cut idle inspector
  polling overhead and avoids allocating unused output-key arrays in
  `AnalysisBuildSession`.
- **Entry binding, queued edits & preset edge cases
  (`MeshiaCascadingAvatarMeshSimplifierEditor*.cs`, `AvatarProtectionPreset.cs`)**:
  keeps cached measurements and queued edits bound to the intended renderer
  across entry removal, reordering, script reorders during debounce/delayed
  dispatch, and Undo/Redo, and fixes edge cases in automatic limb-joint clothing
  detection and role classification.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and
passed the full Meshia EditMode test suite (**525 / 525** tests across
`Meshia.MeshSimplification.Runtime.Tests` [205] and
`Meshia.MeshSimplification.Ndmf.Editor.Tests` [320], 0 failures, 0 skips, 0
leaked temporary fixture meshes), including new regression tests for FA-QEM
topology/replay caching, in-place build and live-preview invalidation,
fingerprint deduplication across sync/async searches, entry reordering, idle
polling, and preset classification edge cases. Verified across representative
multi-outfit NDMF builds and live in-game VRChat dogfooding. `vpm.py
release-check` and all **14 / 14** distribution tests passed. Hosted Unity CI
skips Unity tests when license credentials are absent; published archive and
VPM feed verification remain separate release gates.

Version `1.3.4` refines role-aware protection presets, updates the cascading
component defaults and protection icon cycle, and adds automatic knee/elbow
joint protection for limb-spanning clothing so tight garments and gloves deform
cleanly out of the box without manual per-mesh tuning.

- **Role-aware Aggressive defaults (`MeshiaCascadingAvatarMeshSimplifierEditor`)**:
  newly added cascading components, newly discovered meshes, **Add to Meshia**,
  and **Reset** now initialize with role-aware **Aggressive** protection options
  while preserving existing saved entries and customizations on upgrade.
- **Ascending protection toggle (`MeshiaCascadingAvatarMeshSimplifierEditor.Entries`)**:
  changes the per-mesh protection icon cycle to **gray → yellow → green → gray**
  with localized EN/JA tooltips; clicking a yellow icon once promotes the mesh
  to green with at least **Conservative** geometry and deformation limits
  (preserving any tighter custom limits) for one-click fixes on close-fitting
  clothing.
- **Automatic knee/elbow limb-clothing protection (`AvatarProtectionPreset`)**:
  adds `AvatarMeshRole.LimbClothing`, detecting clothing with blended vertex
  weights across humanoid knee (`UpperLeg <-> LowerLeg`) or elbow
  (`UpperArm <-> LowerArm`) bone pairs (resolved through Modular Avatar
  `MergeArmature`) and applying `AutoDeforming` with automatic joint-transition
  protection under both **Aggressive** (`~1 mm`, clamped `0.001-0.0015`) and
  **Extreme** (`~1.5 mm`, clamped `0.0012-0.0020`), plus localized preset
  summary reporting (`{0} joint clothing` / `関節衣装 {0}`).
- **Tighter hand/body presets & smarter accessory filtering (`AvatarProtectionPreset`)**:
  keeps curl-safe hand/glove skinning bounds (`Strength = 1.0`,
  `MaxWeightDistance = 0.15`, `MaxDiscardedWeight = 0.05`) under both
  **Aggressive** (`0.0006`) and **Extreme** (`0.0008`, relaxing to `0.002` when
  explicitly masked); tightens anatomical **Body** skinning weights under
  **Aggressive** (`1.0 / 0.15 / 0.05 / 0.001`) and caps explicitly masked
  **Body** meshes at `0.0015` under **Extreme**; requires multi-bone vertex
  blending (`>= 1%` vertices with secondary weight `>= 0.05`) for
  `PhysBoneClothing` so rigid dangling props fall through to standard clothing;
  and prevents explicit non-hair accessories (earrings, pins, clips, ribbons,
  bows, halos, hats, crowns, glasses, chokers, necklaces) inside hair prefabs
  from inheriting `Hair` solely via ancestor container names.
- **Documentation (`README.md`)**: updates English and Japanese default,
  preset, and protection-cycle guidance to match `1.3.4` behavior.

Validation: Unity `2022.3.22f1` with Burst enabled compiled with 0 errors and
passed the full Meshia EditMode test suite (**500 / 500** tests across
`Meshia.MeshSimplification.Runtime.Tests` [203] and
`Meshia.MeshSimplification.Ndmf.Editor.Tests` [297], 0 failures, 0 skips, run
within a `977 / 977` project-wide EditMode pass), including new regression
tests for `Hands`, `Body`, `LimbClothing`, rigid PhysBone filtering, hair
prefab accessory exclusion, role-aware defaults, and the ascending
Yellow-to-Green toggle. Verified across representative multi-outfit NDMF builds,
animated bending/clipping checks (including deep 130-degree knee bends and full
body animation sweeps), and live in-game VRChat dogfooding on optimized
avatars. `vpm.py release-check` and all **14 / 14** distribution tests passed.
Hosted Unity CI skips Unity tests when license credentials are absent, and
published archive/feed verification remain separate release gates.

Version `1.3.3` surfaces **Remove Invalid Entries** (`無効な項目を削除`) directly
above the mesh list whenever invalid or `EditorOnly` entries are present, and
cleans up two nullable compiler warnings in `DecimationMasks.cs`. There are no
geometry or runtime simplification behavior changes relative to `1.3.1`/`1.3.2`.

- **Auto-surfaced invalid-entries bar (`MeshiaCascadingAvatarMeshSimplifierEditor`)**:
  stays hidden when all entries are valid and appears automatically above the
  mesh list with a localized EN/JA count and one-click **Remove Invalid Entries**
  button whenever any missing, `EditorOnly`, or 0-triangle entry is in the list
  (keeping the button inside **Calculation details** as well). Refreshes
  `.editor-only` red highlights live when tags change, rebuilds the list cleanly
  after removal, and supports Undo.
- **Compiler & manifest hygiene**: silences both `CS8602` nullable warnings in
  `Ndmf/Editor/DecimationMasks.cs`, fully qualifies `UnityEngine.UIElements.Image`
  in the cascading inspector, and escapes `\u2014` in `package.json` so the
  manifest remains pure ASCII.

Validation: Unity 2022.3.22f1 with Burst enabled compiled with 0 errors and 0
warnings and passed the full Meshia EditMode test suite (**494 / 494** tests
across Runtime and NDMF Editor test assemblies, 0 failures, 0 skips, including
the new `ShouldSurfaceInlineRemoveInvalidEntriesRowAndSupportUndo` test).
`vpm.py release-check` and all **14 / 14** distribution tests passed. Runtime
geometry behavior is unchanged from `1.3.1`/`1.3.2`; hosted Unity CI skips Unity
tests when license credentials are absent, and published archive/feed
verification remain separate release gates.

Version `1.3.2` rebrands the fork to **Meshia Kai** (**Meshia 改**) across the
Unity Inspector, package metadata, VPM listing, README, and documentation sites
to avoid confusion with upstream Meshia, while preserving all package/listing
IDs, namespaces, assembly names, component types, and asset GUIDs for seamless
in-place upgrades. There are no geometry or runtime simplification behavior
changes relative to `1.3.1`.

- **Unity Inspector branding (`MeshiaCascadingAvatarMeshSimplifierEditor`)**:
  adds the **Meshia 改** logo (`Ndmf/Editor/MeshiaKaiLogo.png`) next to **Auto
  Adjust** with localized tooltips (**Meshia Kai** in English, **Meshia 改** in
  Japanese) and responsive layout down to narrow Inspector widths.
- **Package, VPM listing, and documentation branding**: updates package
  `displayName` and VPM repository title to **Meshia Kai** with author
  attribution **DrCain**, adds theme-adaptive light/dark **Meshia 改** header
  logos to `README.md` and `.docfx/index.md`, updates the VPM landing page
  header and DocFX icon, refreshes the English and Japanese Inspector
  screenshots in `README.md`, and refreshes the 70k avatar comparison renders
  (`157,848 → 69,968` triangles with the **Aggressive** preset and **Auto
  Adjust**).

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**493 / 493** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips). English and Japanese Inspector layouts were
visually verified against live `rurune_kaihen` NDMF builds, and `vpm.py
release-check` plus all **14 / 14** distribution tests passed. Runtime geometry
behavior is unchanged from `1.3.1`; hosted Unity CI skips Unity tests when
license credentials are absent, and published archive/feed verification remain
separate release gates.

Version `1.3.1` fixes self-clipping on closely spaced double-walled and
PhysBone-driven clothing layers during motion and swaying, and includes the
updated VPM landing page layout from `main`.

- **Wider, skin-weight-aware thin-shell pairing (`FaQemThinShellPairs` /
  `SimplifyJob.FaQem`)**: widens thin-shell seeding (`0.0055 * scale`) and
  tapered reversed-winding propagation (`0.0180 * scale` with `1.75x` thickness
  continuity) so multi-millimeter linings and ruffled cloth stay paired across
  curved folds; adds inward-normal and convex-both-sides curvature guards
  (`min(k_u, k_v) * dist < 0.75`) so solid fingers/toes are rejected; requires
  compatible skin weights across paired walls (`TotalVariation <= 0.35`) so
  opposite walls stay locked to the same bone motion; and interpolates paired
  follower offsets along the master collapse (`ComputeLerpFactor`) instead of
  fixed midpoint averaging.
- **PhysBone-driven clothing protection in presets (`AvatarProtectionPreset`)**:
  adds reflection-based `VRCPhysBone` bone-chain discovery (supporting
  unassigned `rootTransform` fallback to the component `Transform`,
  `ignoreTransforms`, enabled state, and Modular Avatar `MergeArmature` bone
  maps) and classifies multi-bone clothing with `>= 10%` dominant PhysBone
  vertices as `PhysBoneClothing`. Under **Aggressive** and **Extreme**,
  `PhysBoneClothing` retains `AutoDeforming` skinning protection with
  `DefaultHandBones` joint transitions and monotonic world-scaled deviation caps
  (`0.0010–0.0015` under **Aggressive**, `0.0012–0.0020` under **Extreme**),
  and appears in the EN/JA preset summary (`{0} PhysBone` / `PhysBone {0}`).

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**493 / 493** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips, including 4 new regression tests for tapered
thin-shell sway pairing, `PhysBoneClothing` detection, Unity fake-null
`rootTransform` fallback, and preset deviation monotonicity). Live NDMF avatar
builds (0 fatal errors, 0 warnings) were verified across multiple multi-mesh
VRChat avatars, and the maintainer verified representative avatars with swaying
double-walled clothing in VRChat in VR. `vpm.py release-check` and all
**14 / 14** distribution tests passed. Hosted Unity CI skips Unity tests when
license credentials are absent; no new VCC/ALCOM GUI installation test is
claimed specifically for `1.3.1`, and published archive/feed verification
remain separate release gates.

Version `1.3.0` is the stable release consolidating `1.3.0-beta.1` through
`1.3.0-beta.9` on top of `1.2.2`, adding per-mesh **Protected areas**, paired
thin-shell collapse, replay-cached **Analyze Build**, role-based presets with
wrist/ankle joint protection, tiered protection-bounded budget fitting, and
first-start/localization polish.

- **Protected areas (FA-QEM)**: locks chosen regions of a mesh unchanged while
  simplifying the rest, combining multiple entries per mesh across three modes:
  **BlendShape** (all, searchable picker, or wildcard name filter with
  millimeter move threshold and surface-distance **Expand area** across UV
  seams), **Material slots** (searchable submesh picker), and **Painted
  texture** (UV0 mask per material slot with optional `MaskTextureEditor`
  integration). Includes live locked vertex/triangle counts, Scene view **Show
  area** preview, fail-closed safety on missing/incompatible masks, and C#
  defaults when adding entries.
- **Paired thin-shell collapse & normal-aware surface envelope**: adds
  Burst-compatible thin-shell pairing (`FaQemThinShellPairs`) so opposite-facing
  thin double-walled cloth shells collapse atomically in lockstep without inner
  poke-through, and updates `FaQemSurfaceEnvelope.ContainsFacing` so sampled
  faces must match an original surface facing the same hemisphere.
- **Faster Analyze Build & smarter budget fitting**: introduces a bounded
  content-addressed FA-QEM replay cache (`FaQemReplayCache`) shared across NDMF
  Preview and **Analyze Build**, run-scoped unchanged-mesh reuse, parallel
  `FaQemCountProfile` measurement, three-tier protection-bounded reduction
  planning down to measured FA-QEM floors, proportional budget increases, early
  short-circuiting on infeasible targets with estimated minimum totals, and
  **BudgetBreakdown** diagnostics with unmapped mesh reporting and **Add to
  Meshia**.
- **Role-based presets, 8-pair limb joints, & Inspector polish**: replaces
  binary preset heuristics with role classification (`Face`, `Body`, `Hands`,
  `Hair`, `Clothing`, `Rigid`) using VRChat descriptor links, facial
  blendshapes, Modular Avatar `MergeArmature` resolution, dominant hand/finger
  weight ratios, and EN/JA hair metadata; expands `AutomaticJointProtection`
  from 4 to 8 pairs (adding wrists and ankles alongside knees and elbows);
  adds world-scaled deviation limits (`Extreme` open clothing `~3.0 mm`, hair
  `~1.5 mm`), active preset highlight and role summary, single-Undo **Reset**,
  accurate unanalyzed first-start counts without spurious Auto Adjust on bind,
  live `Protected areas` ListView header localization, and updated EN/JA
  tooltips, README, and VPM landing page text.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**489 / 489** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips) on the `1.3.0-beta.9` runtime/editor baseline;
after the final tooltip, DocFX comment, and VPM page polish commit, Unity
compiled with 0 errors and all **64 / 64** `InspectorLocalizationTests` passed
(0 failures, 0 skips). Live NDMF **Analyze Build**, rendered visual checks
(including thin double-walled cloth and BlendShape-protected areas), and EN/JA
Inspector checks were verified across representative multi-mesh avatars.
`vpm.py release-check` and all **13 / 13** distribution tests passed. Hosted
Unity CI skips Unity tests when license credentials are absent; no new VRChat
in-game session or VCC/ALCOM GUI installation test is claimed specifically for
`1.3.0`, and published archive/feed verification remain separate release gates.

Version `1.3.0-beta.9` fixes misleading polygon counts when adding
**Meshia Cascading Avatar Mesh Simplifier** for the first time, prevents
spurious automatic target slashing during initial Inspector binding, and
polishes live Inspector localization and Japanese texture-mapping tooltips.

- **Accurate unanalyzed first-start state**:
  - Prevents `AutoAdjustEnabledToggle` from firing its value-changed callback
    during initial UI Toolkit `Bind` (`false → true`), stopping first-time
    component addition and Inspector re-selection from silently calling
    `AdjustQuality()`, slashing enabled mesh allocations down to ~70,000, or
    recording a spurious `"Adjust Quality"` Undo step before any calculation.
  - Keeps unanalyzed components explicitly marked `Build result: not analyzed`
    and `Analyze to check the final triangle count.` instead of displaying
    partial active-mesh preview totals (`Last preview estimate`) or
    uncalibrated `AAO estimate` totals before a build analysis exists.
  - Tracks per-node ownership (`TriangleCountOwners`) in
    `MeshiaMeshSimplifierPreviewBase` so disposing a preview node clears stale
    cached preview counts without erasing a live successor node's counts during
    refresh.
  - Parks unmeasured per-mesh sliders (`displayed < 0`) at `highValue` instead
    of `0`, keeps unmeasured sliders and integer fields disabled while showing
    `—`, skips cached preview fallback while preview work is pending, and
    replaces placeholder UXML defaults (`42` / `99999`) with `0`.
- **Live `Protected areas` ListView localization & Japanese wording polish**:
  - Updates `LocalizationProvider` and `DecimationMaskDrawer` so switching
    languages live in the Inspector immediately re-localizes `Protected areas`
    ListView headers and controls, and clarifies Japanese UV/texture-mapping
    tooltips and `README.md` descriptions.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**489 / 489** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips, including new regression tests for first-time
component addition, preview cache disposal ownership, and live `Protected areas`
ListView localization), plus live first-start Inspector verification on a
multi-mesh avatar in Unity. `vpm.py release-check` and all **13 / 13**
distribution tests passed. This remains a prerelease; no new VRChat in-game or
published-feed installation test is claimed, and published archive/feed
verification remain separate release gates.

Version `1.3.0-beta.8` adds paired thin-shell collapse and normal-aware surface
envelope validation to eliminate poke-through artifacts on thin double-walled
cloth under aggressive/extreme budgets, and graduates **Protected areas** out
of experimental status.

- **Paired thin-shell collapse**: adds Burst-compatible thin-shell detection
  (`FaQemThinShellPairs`) and synchronized Master/Follower collapse handling in
  FA-QEM. Opposite-facing double-walled shells (such as solidified skirts,
  petticoats, and frills within `0.01%–0.32%` of mesh diagonal, propagated
  across reversed-winding triangle twins up to `0.45%` for components of at
  least 16 pairs) collapse both walls atomically with symmetric protection
  sharing, survivor pinning at mixed paired/unpaired boundaries, strict
  normal-flip/skinning/topology guards on the follower wall, and bit-exact
  replay/analysis-batch parity (`PairedWithNext`).
- **Normal-aware surface envelope (`ContainsFacing`)**: updates
  `FaQemSurfaceEnvelope` checks during FA-QEM edge collapse so sampled face
  centers must lie within `MaxSurfaceDeviation` of an original triangle facing
  the same hemisphere, preventing thin front-wall triangles from passing the
  deviation guard against an opposite-facing back wall.
- **Extreme preset deviation rebalance**: adjusts `ExtremeOpenTargetMeters`
  from `2.2 mm` to `3.0 mm` (within the existing `[0.0020, 0.0050]` relative
  clamps) so **Extreme** continues to reach `70,000` cleanly after removing
  opposite-wall envelope cheating while keeping paired double-walled cloth
  free of poke-through.
- **`Protected areas` graduation & docs cleanup**: removes the `(experimental)`
  label from **Protected areas** across the inspector UI and EN/JA
  localizations (unifying Japanese wording to `保護する領域`), removes stale
  `"beta"` wording in `README.md`, updates automatic joint-protection docs to
  include wrists and ankles alongside elbows and knees, and resolves an
  unfocused-Editor timing race in `DecimationMaskTests`.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**486 / 486** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips, including 5 new tests covering
`ContainsFacing`, curved double-walled thin-shell collapse without
poke-through, air-gap non-pairing, symmetric paired-wall protection, and
bit-exact replay/analysis-batch parity), plus live NDMF **Analyze Build** and
visual render checks across representative multi-mesh avatars.
`vpm.py release-check` and all **13 / 13** distribution tests passed. This
remains a prerelease; no new VRChat in-game or published-feed installation test
is claimed, and published archive/feed verification remain separate release
gates.

Version `1.3.0-beta.7` improves avatar protection preset accuracy, expands
surgical limb joint protection, enables tiered protection-bounded FA-QEM budget
fitting, and fixes the cascading inspector **Reset** action.

- **Role-based protection presets & surgical limb joints**: replaces binary
  preset detection with explicit role classification (`Face`, `Body`, `Hands`,
  `Hair`, `Clothing`, `Rigid`, `FallbackProtected`) using `VRCAvatarDescriptor`
  face/eyelid links, facial blendshape detection, Modular Avatar `MergeArmature`
  bone resolution, dominant hand/finger weight ratios (eliminating long-sleeve
  cuff false positives and bone-name substring collisions), and expanded EN/JA
  hair detection across renderer, mesh, ancestor prefab, material, and weighted
  bone names. Expands exact two-sided `AutomaticJointProtection` pairs from 4 to
  8 (adding wrists and ankles alongside elbows and knees) while **Aggressive**
  and **Extreme** narrow `PreserveJointTransitions` on `Body`/`Hands` to hand
  and finger bones.
- **World-scaled deviation & mask-aware Extreme relaxation**: normalizes
  `MaxSurfaceDeviation` against mesh world bounds diagonal within safe relative
  clamps for open clothing (**Aggressive** `~1.0 mm`, **Extreme** `~2.2 mm`),
  unmasked hair under **Extreme** (`~1.5 mm`, retaining `AutoDeforming` weight
  and border guards), and unprotected regions of enabled, configured
  `ProtectedAreas` masks under **Extreme**.
- **Tiered protection-bounded FA-QEM budget fitting**: upgrades
  `MeasuredMeshBudget` reduction planning to three-tier proportional
  water-filling (`0–25%` across all unlocked meshes, then `25–50%` and down to
  each mesh's measured `FaQemCountProfile` protection floor for guarded FA-QEM
  entries with `MaxSurfaceDeviation > 0`), allowing avatars with heavily
  floored hair cards or unmapped meshes to reach `70,000` cleanly without
  rolling back on the 25% per-run cap while keeping unprotected and non-FA-QEM
  meshes capped at 25%.
- **Preset UI feedback, unit accuracy, & Reset fix**: highlights the matching
  active preset button, displays a localized role summary beneath the preset
  row, inherits the active preset when clicking **Add to Meshia** on unmapped
  meshes, displays actual `MaxSurfaceDeviation` fractions alongside approximate
  world-space millimeters in tooltips and floor hints, and fixes **Reset** to
  restore allocations, exclusions, locks, initial protection options, and
  joint-bone defaults in a single Undo step while clearing stale build analysis
  and refreshing the inspector immediately (preserving each mesh's algorithm and
  `ProtectedAreas`). Includes updated English/Japanese localizations and
  `README.md` documentation.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**481 / 481** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips, including 10 new test cases covering
sleeve-cuff filtering, bone-substring exclusions, ancestor/material hair
detection, renamed facial-blendshape detection, configured-mask guards,
world-scaled deviation clamps, active-preset detection, **Add to Meshia** preset
inheritance, 8-pair wrist/ankle joint protection, full **Reset** + Undo
restoration, and tiered FA-QEM protection-bounded reduction fitting), plus live
NDMF **Analyze Build** verification across representative multi-mesh avatars.
`vpm.py release-check` and all **13 / 13** distribution tests passed. This
remains a prerelease; no new VRChat in-game or published-feed installation test
is claimed, and published archive/feed verification remain separate release
gates.

Version `1.3.0-beta.6` significantly accelerates **Analyze Build** and improves
automatic budget fitting accuracy and infeasibility reporting.

- **Content-addressed FA-QEM replay cache**: adds a bounded LRU cache keyed by a
  Burst-hashed 128-bit mesh geometry/skinning/blendshape content fingerprint,
  canonicalized `PreserveBones` mask, `MeshSimplifierOptions`, and
  `ProtectedVertexSelection`. Shared across NDMF Preview and **Analyze Build**,
  so unchanged FA-QEM meshes reuse precomputed collapse sequences in parallel
  instead of re-running full decimation from scratch on verification passes or
  repeat analyses. Normal Play Mode and VRChat upload builds retain their direct
  uncached simplification path.
- **Run-scoped unchanged-mesh reuse & parallel profile measurement**: within an
  **Analyze Build** run, meshes whose target and inputs are unchanged since the
  previous verification pass reuse cloned output meshes directly; missing FA-QEM
  count profiles are prepared in parallel and exact `FaQemCountProfile` binary
  searches eliminate sequential profile stalls and protection-floor target drift.
- **Proportional increase planning**: when a build lands below the target budget,
  automatic fitting now distributes triangle increases proportionally across all
  unlocked meshes (weighted by source headroom and probing past protection
  floors via exact count profiles) instead of filling meshes one by one in list
  order.
- **Doomed verification-build short-circuit & actionable `NoCapacity` message**:
  when the initial measurement proves remaining unlocked headroom cannot reach
  the target budget (guarded against downstream mesh inflation/amplification),
  **Analyze Build** skips futile extra verification builds, preserves strict
  rollback to starting allocations, and reports the estimated lowest reachable
  triangle count in English and Japanese.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**471 / 471** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips, including 9 new test cases covering bit-exact
analysis-batch replay/reuse equivalence, cache key invalidation, exact
`FaQemCountProfile` inverse lookups, floor-drift avoidance, proportional
increase planning, and doomed-build short-circuit guards), plus bit-exact output
verification against uncached NDMF avatar builds. `vpm.py release-check` and all
**13 / 13** distribution tests passed. This remains a prerelease; no new VRChat
in-game or published-feed installation test is claimed, and published
archive/feed verification remain separate release gates.

Version `1.3.0-beta.5` adds **Material slots** protection, live protected-area
vertex/triangle statistics, cleaner new-mask defaults, and actionable
**BudgetBreakdown** diagnostics for unmapped meshes and protection floors.

- **Material slots protection mode**: adds `MaterialSlots` alongside **Painted
  texture** and **BlendShape** under **Protected areas (experimental)**, with a
  searchable multi-select picker so entire submeshes (such as face/eye materials
  on a combined `Body` mesh) can be protected directly without creating a mask
  texture, while also locking coincident seam vertices.
- **Live locked vertex/triangle counts & mask defaults**: displays a cached live
  summary of locked vertices and triangles across all mask modes alongside
  **Show area**; initializes newly added `ProtectedAreas` entries with proper
  defaults (`Enabled = true`, `BlendShapeMode = Selected`, `0.01 mm` move
  threshold, `0 mm` expand area) without touching existing saved masks; and
  guards `DecimationMasks.MaskSignature` against Unity fake-null references.
- **BudgetBreakdown diagnostics**: surfaces surviving build renderers that are
  not yet tracked by Meshia—offering a one-click **Add to Meshia** button for
  scene-backed meshes and fixed-cost display for build-generated meshes—and adds
  actionable floor and stricter-default hints when protection limits further
  reduction.
- **Extreme preset on masked Body/Face meshes**: allows **Extreme** to relax
  `MaxSurfaceDeviation` to `2 mm` on unprotected regions of explicitly masked
  `Body`/`Face` meshes while keeping masked regions locked. Includes full
  English and Japanese localizations and updated `README.md` documentation.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**462 / 462** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips, including 6 new MaterialSlots, mask-defaults,
BudgetBreakdown unmapped-renderer/hint, and Extreme masked-mesh preset tests).
`vpm.py release-check` and all **13 / 13** distribution tests passed.
This remains a prerelease; no new VRChat in-game or published-feed installation
test is claimed, and published archive/feed verification remain separate release
gates.

Version `1.3.0-beta.4` fixes cascading inspector measurement state for disabled
meshes and preserves build analysis estimates across reversible mesh toggles.

- **Disabled meshes in NDMF Preview**: gates preview output requests on active,
  enabled, non-`EditorOnly` mesh renderers so inactive GameObjects or disabled
  `Renderer` components (which NDMF Preview skips) no longer stay stuck on
  `"Measuring the requested output. The count will update when ready."` or spin
  on slider edits. After **Analyze Build**, disabled meshes use build/on-demand
  measurements cleanly; disabling a mesh while a preview edit is pending cancels
  the wait immediately.
- **Reversible mesh toggles**: records a compact avatar active/enabled state
  fingerprint (ignoring non-mesh renderers such as `ParticleSystemRenderer`) and
  treats `GameObject.m_IsActive`, `Renderer.m_Enabled`, and Meshia component
  toggles (plus their Undo/Redo) as reversible rather than permanently bumping
  external geometry invalidation. Toggling an avatar mesh or Meshia `Enabled`
  checkbox off still marks the build out of date while off, and turning it back
  on immediately restores `Measured output` / `Estimated output` and clears the
  out-of-date state. Toggling unrelated scene objects outside the avatar no
  longer invalidates the avatar's analysis.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**456 / 456** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips, including 6 new disabled-renderer, reversible
Hierarchy/entry toggle, Undo/Redo, and `ParticleSystemRenderer` regression
cases). `vpm.py release-check` and all **13 / 13** distribution tests passed.
This remains a prerelease; no new VRChat in-game or published-feed installation
test is claimed, and published archive/feed verification remain separate release
gates.

Version `1.3.0-beta.3` extends **Protected areas (experimental)** with
**BlendShape** vertex protection alongside painted UV0 texture masks.

- **BlendShape protection mode**: each entry under **Protected areas (experimental)**
  now switches between **Painted texture** and **BlendShape** (existing painted
  mask settings remain compatible and can be combined with blendshape entries on
  the same mesh).
- **Flexible blendshape selection**: supports **All blendshapes**, **Selected
  blendshapes** via a virtualized searchable multi-select picker (with search,
  Select/Clear shown, Selected only filter, missing-shape cleanup, and cached
  per-shape moved-vertex counts), and **Name filter** (case-insensitive
  comma/semicolon-separated substrings or `*`/`?` wildcards such as
  `vrc.v_*, Eye*`).
- **Move threshold & surface expansion**: exposes **Move threshold (mm)**
  (default `0.01` mm at 1x mesh scale; `0` protects any moved vertex) and
  **Expand area (mm)**, which grows protection along the connected mesh surface
  across UV/normal seams using geodesic surface distance without jumping across
  air gaps to disconnected parts.
- **Preview, build, overlay, and docs**: unifies blendshape protection across
  Edit Mode preview, NDMF builds, budget analysis/on-demand slider re-measurement,
  UV preview, and live Scene-view **Show area** overlay (with fallback display
  for thin/isolated protected vertices); fails closed on empty/missing/unmatched
  selections; updates English/Japanese inspector localization and `README.md`.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**450 / 450** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips, including 7 new blendshape protection and
surface-expansion regression cases), live Edit Mode / Play Mode checks, and
NDMF build vs. direct reduction parity checks. `vpm.py release-check` and all
**13 / 13** distribution tests passed. This remains a prerelease; no new VRChat
in-game or published-feed installation test is claimed, and published
archive/feed verification remain separate release gates.

Version `1.3.0-beta.2` is an experimental beta building on `1.3.0-beta.1` painted
protection masks with broad runtime, NDMF/preview, mask, and inspector fixes plus
performance improvements.

- **Painted protection masks**: prevents opposite-edge collapses from deleting
  explicitly protected corner/ear vertices and pins degenerate faces touching
  protected vertices; fixes `Clamp` UV sampling at `u == 1` / `v == 1`, `Repeat`
  boundary-edge coverage, and `NaN` UV fail-closed protection; fixes Scene-view
  **Show area** overlay double-scaling on scaled skinned meshes and batches
  overlay drawing into a single mesh pass; fixes standalone inspector Japanese
  localization for **Protected areas**, non-FA-QEM masked analysis reporting, and
  preview cache aliasing/invalidation when mask lists change.
- **Preview, NDMF, and performance**: fixes preview replay cancellation so rapid
  Edit Mode slider drags reliably update the displayed mesh without stalling;
  greatly reduces cut-overlap preparation time (lazy rim/BVH construction and
  sorted edge matching) and speeds up FA-QEM surface-envelope, count-measurement,
  and blendshape-tangent passes; unifies Modular Avatar clothing bone mapping
  across build, preview, and UV preview; excludes `EditorOnly` objects from
  preview target groups; hardens AAO cut handling for `baseVertex` and
  non-readable meshes.
- **Runtime, inspector, and docs**: fixes `SNorm`/`UNorm` vertex attribute
  conversion, NaN/duplicate blend-weight merging, seam-flag centering,
  non-triangle submesh writing, and native-allocation error-path leaks; keeps
  mesh sliders available after toggling protection status (preserving unchanged
  meshes' build measurements and re-measuring changed meshes lazily on demand);
  fixes inspector Undo grouping, multi-object options editing, repeated external
  sync of the **Enable NDMF Preview** toggle, and UV preview window cleanup;
  cleans unused locale entries while keeping English/Japanese parity;
  incorporates the `d4rkAvatarOptimizer` compatibility notice in `README.md`.

Validation: Unity 2022.3.22f1 with Burst enabled passed the full Meshia
EditMode test suite (**443 / 443** tests across Runtime and NDMF Editor test
assemblies, 0 failures, 0 skips) plus **94 / 94** post-fix budget and preset
regression tests confirming preview preferences stay intact, live Edit Mode
slider verification, and 1:1 Edit Mode preview vs. NDMF build parity checks on
painted masks. `vpm.py release-check` and all **13 / 13** distribution tests
passed. This remains a prerelease; no new VRChat in-game or published-feed
installation test is claimed, and published archive/feed verification remain
separate release gates.

Version `1.3.0-beta.1` adds experimental painted protection masks for FA-QEM.
Under each mesh's cogwheel, **Protected areas (experimental)** selects a material
slot and a saved UV0 mask. White keeps geometry and its vertex/blendshape data;
black permits reduction subject to the usual settings. Optional MaskTextureEditor
integration provides Create/Edit controls. Imported masks also work without it.
Save paint before checking preview or building. English and Japanese instructions
cover the workflow and conservative protection around seams and painted edges.

Masks remain active independently of presets and the ordinary protection icon.
If mask data or source correspondence cannot be resolved, Meshia retains the
whole affected mesh with a warning. Non-FA-QEM algorithms also retain meshes
with selected protection. This beta does not modify AAO or Modular Avatar and
cannot guarantee preservation by later plugins.

Validation: Unity 2022.3.22f1 with Burst enabled; 22 focused EditMode checks passed,
covering mask retention, checkbox Undo, inactive builds, and installed AAO/MA cut
compatibility. An additional prefab save/reload and texture-reimport check passed
when invoked directly in the Editor. Representative full NDMF builds and the
maintainer's Play Mode/upload checks passed. The earlier broader run passed
396/400; its four joint-selection and preview invalidation/cancellation failures
also reproduced on unchanged main in a focused managed-job comparison. They are
not reported as passing. Distribution validation and all 12 packaging tests
passed. Published archive and feed verification are separate release gates.

Version `1.2.2` fixes stale input counts and slider ranges after supported AAO
Remove by BlendShape cuts. **Original** now shows the triangles available before
Meshia simplification, after supported cuts, and refreshes together with the slider
range when cut selections change or are undone/redone. These display updates do
not change saved allocations or protection settings. English/Japanese tooltips
and usage documentation clarify which input stage the count represents; later
build tools can still change the final output.
Validation passed all **389 Unity EditMode tests** in Unity 2022.3.22f1 with zero
failures or skips, including a regression covering live selection changes,
Undo/Redo, complete removal, and settings preservation, plus **12 distribution
tests**. The maintainer also confirmed the fix in the live inspector.

Version `1.2.1` is a wording-only maintenance patch. The inspector group is
now **Preset** / **プリセット**, and the Japanese choices are **弱・中・強**
for Conservative / Aggressive / Extreme. Japanese tooltips explain reduction
strength; related Undo labels and English/Japanese README references are updated.
The Japanese triangle labels are **目標三角形数** and **三角形数予算**.
Algorithms, preset values, protection behavior, and saved settings are unchanged.
Validation passed 63 Unity inspector EditMode tests in Unity 2022.3.22f1 with
zero failures or skips, plus 12 distribution tests.

Version `1.2.0` promotes the `1.2.0-beta.1` implementation to stable without
changing simplification behavior, protection defaults, or saved avatar settings.
It includes FA-QEM texture-mapping preservation, supported cut/contact protection,
automatic humanoid knee/elbow support, revised reduction presets, and faster
interactive previews with corrected Undo/Redo behavior. Texture-mapping and
contact protection retain their documented experimental limitations.

Release validation on 2026-10-08 passed all **388 Unity EditMode tests** in Unity
2022.3.22f1: 167 runtime tests and 221 NDMF/editor tests, with zero failures or
skips. The tested checkout matches the beta implementation. This automated run
does not constitute a new in-game bending check. Existing per-mesh settings are
preserved on upgrade; enabling protection restores those settings rather than
resetting their limits. For thin folded clothing, a loose surface-deviation limit
can still allow visible intersections. Check representative poses and use Analyze
Build to verify the complete output and budget after tuning protections.

Version `1.2.0-beta.1` also extends FA-QEM's per-mesh Auto policy to resolve humanoid knee/elbow pairs,
including separate clothing rigs through stock MA Merge Armature mappings. The
reduction kernel preserves only connected dominant-weight transitions for those
pairs and one source support ring. Mapping dependencies invalidate preview caches;
slider replay reuses the prepared result. Manual policies, legacy Auto, and No
protection do not gain this automatic guard. Unmapped custom rigs retain the
existing weight checks. English/Japanese cogwheel explanations and documentation
describe the independent automatic and manual protection. Saved avatar settings
are not rewritten. Validation passed 388 Unity EditMode tests, followed by 79
focused integration/inspector tests after the final mapping and tooltip changes,
and 12 distribution tests. Live editor inspection detected the knee support bands
on both sampled tights meshes. A new in-game bending check remains pending.

Version `1.2.0-beta.1` starts the 1.2.0 release series, incorporating the published
`1.1.3-beta.1` through `1.1.3-beta.7` changes and the interactive preview work
previously prepared as an unpublished `1.1.3-beta.8` draft. Since stable `1.1.2`,
the main additions are experimental per-mesh texture-mapping preservation with
Low/Medium/High strength controls (new/reset settings default to On/Medium 5000),
supported AAO cuts and MA visibility-boundary protection, experimental clothing
contact/deformation protection around supported cuts, and the Extreme protection
preset with a revised reduction range. Existing saved settings are retained.
The earlier beta entries below describe each feature and its limitations.

This beta improves interactive FA-QEM previews. Slider-only edits
reuse exact reduction sequences and unchanged mesh outputs. Initial preparation
avoids unused legacy work, repeated surface queries, and unchanged edge candidates.
Full-detail meshes defer their reduction sequence until an edit needs it.

With NDMF Preview enabled, FA-QEM sliders remain editable after protection changes.
The latest requested output waits for fresh preview measurements instead of using
the previous protection settings. Analyze Build still verifies the complete final
avatar. Undo and Redo restore measured slider values and cancel obsolete edits.
The calculating indicator remains active until the preview is displayed. Inspector
refreshes share settings snapshots and skip hidden calculation details.

Before the automatic joint support addition, Unity 2022.3.22f1 passed **385 EditMode tests**, including replay/fresh
output parity, protection cycling, rapid pending edits, Undo/Redo, deferred count
preparation, concurrent measurements, and disposal during measurement. Local
comparison runs matched all 19 sampled output mesh fingerprints before and after
the final deferred-preparation change. The user confirmed interactive behavior.
These timings and checks do not establish performance on every avatar or constitute
a new in-game geometry validation. No protection preset defaults or private avatar
settings are changed by this release. English and Japanese guidance is updated.

Version `1.1.3-beta.7` extends the experimental overlap protection around supported
cuts into the covering clothing's bending region. It identifies meaningful bone
influence pairs at contact, follows the corresponding blended region, and retains
the associated joint transitions along with the user's existing joint selection.
Meshes with more than four bone influences per vertex are supported. Detection
uses geometry and weights rather than avatar-specific mesh or bone names.

The resolved protection is shared by synchronous builds, asynchronous previews,
and measured-output trials. It follows Preserve Border Edges and No protection;
serialized user options are not rewritten by the automatic protection. English
and Japanese documentation describes the behavior and remaining limits. This
release does not include private avatar tuning or change protection preset defaults.

Validation: all 363 Meshia EditMode tests passed in Unity 2022.3.22f1 with stock
AAO 1.9.20 and MA 1.18.7, including four new tests for contact influence selection,
joint-selection merging, variable bone-influence counts, and matching synchronous
and asynchronous simplification. All 12 distribution tests and release prerequisites
passed. Representative complete NDMF builds and static, 90-degree, and 120-degree
bent-knee diagnostics were checked locally. These checks do not establish freedom
from clipping in every pose or outfit. Close clothing layers without a supported
cut remain outside the detection, and stronger protection can prevent fitting a
requested budget. No fresh VCC/ALCOM installation or complete in-game clearance
of this release is claimed. Hosted Unity license-dependent jobs are separate evidence.

Version `1.1.3-beta.6` prepares supported AAO Remove Mesh By BlendShape cuts
before FA-QEM simplification so Preserve Border Edges can retain the new cut
boundaries. This requires AAO 1.9+, non-inverted selection, and clamped
interpolation. MA visibility boundaries are protected independently of the
deformation preset. Stock AAO and MA packages are supported without modification.

Experimental overlap protection limits local shape changes on both meshes near
close-fitting clothing openings over supported cuts. Preview, build output, and
measurement trials share the resolved protection. This is reference-pose surface
protection, not collision prevention: clipping during joint bends or between
nearby clothing layers remains possible. The separate knee-deformation and tie
diagnostic experiments are not included in this release.

Aggressive now uses the previous Extreme baseline; Extreme allows additional
surface deviation on meshes outside the deformation-protected selection.
Existing settings change only when a preset is applied. Budget adjustment
accounts for the changed cut order and handles protection plateaus more robustly;
new protections can retain extra triangles, so fitting the budget is not guaranteed.
Empty cut meshes and implicit single-weight visibility data are handled safely.
English and Japanese documentation explains the supported cases and limits.

Validation: 359 Meshia EditMode tests passed in Unity 2022.3.22f1 with stock
AAO 1.9.20 and MA 1.18.7. Without AAO, 352 passed and seven AAO tests were skipped.
All 12 distribution tests and release prerequisites passed. Representative NDMF
analysis preserved all 797 measured body boundary positions and left original
component settings unchanged; its final measured count remained 338 above a
70,000 target. Static and bent-pose diagnostics identified the remaining clipping
limitations. No complete in-game clearance or fresh VCC/ALCOM installation of
this beta is claimed. Hosted Unity license-dependent jobs are separate evidence.

Version `1.1.3-beta.5` refines Extreme: it retains the default limb and hand
joint-vertex selection, including elbows and knees, and allows a surface deviation
of 0.001 away from protected vertices. Its lighter bone-weight limits remain
unchanged. Apply Extreme again to use the revised preset on existing entries;
saved settings are not migrated automatically. English and Japanese descriptions
explain the revised behavior.

When Prefabulous Generate Twist Bones opts into the Optimizing phase, build order
is explicitly Meshia, then twist generation, then Avatar Optimizer. Prefabulous
remains optional and its earlier phases are unaffected. This ordering does not
fix rig-specific twist deformation or guarantee compatibility with existing
twist-bone weights.

Validation: all 341 Meshia EditMode tests passed locally in Unity 2022.3.22f1,
with zero failures or skips, including Extreme joint preservation and optional
plugin ordering. All 12 distribution tests and release prerequisites passed.
Representative local NDMF builds completed successfully. No fresh in-game
confirmation of the packaged beta or guaranteed triangle budget is claimed.
Hosted Unity jobs may skip without license credentials; local tests are separate.

Version `1.1.3-beta.4` adds an explicit Extreme protection preset for further
reduction. It retains conservative surface, border, seam, face-flip and texture
protection, with lighter bone-weight limits and joint-vertex protection focused
on hands and fingers. Existing settings change only when the preset is applied;
algorithms, targets, exclusions and fixed allocations are retained, with Undo.
Automatic deformation protection now hides the inactive manual override so it
does not appear to report that protection is off. The Original column uses source
mesh counts rather than counts from a different preview processing stage.
English and Japanese UI text and documentation cover the changes.

Validation: all 338 Meshia EditMode tests passed in Unity 2022.3.22f1, with zero
failures or skips. All 12 distribution tests and release prerequisites passed.
The live editor compiled without errors and all six avatar configurations were
unchanged after refresh. The simplification algorithm is unchanged; the new
preset changes explicitly selected settings. No new in-game visual validation
is claimed for Extreme. Texture preservation remains experimental.

Version `1.1.3-beta.3` simplifies experimental texture preservation inside each
mesh's cogwheel: one toggle, Low/Medium/High strength presets, and an editable
number on the same row. Custom values remain supported; the method selector and
Advanced foldout are removed. New and reset options default to enabled with
Medium strength (5000). Existing initialized settings retain their strength and
legacy method until explicitly re-enabled or reset. Narrow inspector layouts
keep the controls visible, and preset/numeric changes stay synchronized.

Validation: 62 inspector EditMode tests passed in Unity 2022.3.22f1, including
300/360/500-pixel layouts in English and Japanese, custom values, Undo, reset,
and serialized-settings preservation. Both live validation editors compiled
without errors. All 12 distribution tests and the release prerequisite check
passed. Geometry implementation is unchanged from beta.2; the new Medium default
changes the strength for new/reset options, with no automatic migration of saved
meshes. Texture preservation remains experimental. At publication, no new in-game
validation was claimed for this UI release or for the Medium default.

Version `1.1.3-beta.2` adds experimental per-mesh texture-mapping preservation
for FA-QEM, including a joint vertex-position/UV solve and tangent rebuilding.
New settings and Reset Options enable both controls at strength 1000. Existing
saved choices retain their values; users can disable either control per mesh.
The gray No protection state bypasses UV preservation. Texture images are not
modified. Existing shape, boundary and deformation protections continue to apply;
UV preservation does not guarantee perfect mapping or prevent all gaps.

The UV attribute quadric is adapted from touma-tw's MIT-licensed Meshia fork;
source attribution and the license notice are retained. Private comparison tools,
research notes, avatar fixtures and rendered comparisons are excluded from this
release and its public commit history. The earlier seam investigation above
remains relevant for incomplete mapping coverage and broader compatibility.

Local Unity 2022.3.22f1 validation passed 331 EditMode tests, including solve
fallbacks, mirrored UVs, tangent/deformation data, asynchronous/batch equivalence,
count profiles, settings identity, saved opt-outs, localization and Undo/Reset.
The user reported a successful in-game visual check on a test avatar at strength
1000. This is not a claim of exhaustive pose/material coverage or a new VCC/ALCOM
installation test. Hosted test availability is reported separately from local tests.


Version `1.1.3-beta.1` fixes blend-shape shading offsets being normalized during
vertex merging. Normal and tangent deltas now retain their magnitude under both
edge and barycentric interpolation. The defect was reproduced with FA-QEM and
Blender Decimate: small shading adjustments could become unit-length offsets,
causing abrupt shading changes when the affected blend shape is active. This
changes shading data, not normal-map textures or saved protection settings.

All 304 local Meshia EditMode tests passed in Unity 2022.3.22f1, with no failures
or skips. Nine new regression cases cover interpolation modes, synchronous and
asynchronous simplification, multiple frames, and zero shading offsets. Six cases
failed before the fix. A live synthetic-mesh check confirmed that normal/tangent
offsets of 0.02/0.03 remain unchanged rather than becoming 1.0. The running editor
reported no compilation errors or warnings. The reported in-game artifact has
not yet been confirmed on the affected avatar; this beta is available for that
comparison. No new VRChat or package-client installation validation is claimed.
Stable `1.1.2` remains available.

Version `1.1.2` removes two editor compiler warnings. Cascading previews use
explicit render-group equality on NDMF 1.13 and newer, preserving the component
and entry-index identity used previously. A version guard retains the legacy API
for older NDMF releases. The localization getter now falls back to English if
the library has no current locale. No simplification algorithms, protection
defaults, avatar settings, or package dependencies change.

All 75 affected preview and inspector EditMode tests passed in Unity 2022.3.22f1
with NDMF 1.14.8, without failures or skips. Regression coverage checks preview
group identity; a live missing-locale check confirmed the English fallback.
The running editor reported no compilation errors or warnings. Older NDMF
compatibility was checked against its API source, not a separate execution of
the test suite. All 12 distribution tests and release prerequisites passed.
No new VRChat or package-client installation validation is claimed for this patch.

Version `1.1.1` fixes mesh object fields displaying None after switching
inspector languages. References remained intact; the localization visitor was
replaying the placeholder text captured before each row received its renderer.
Object fields now translate only their authored label and tooltip, leaving
Unity responsible for displaying the current object. Mesh settings, geometry,
protection defaults, and package dependencies are unchanged.

Both regression checks reproduced the issue before the fix. All 59 inspector
EditMode tests passed in Unity 2022.3.22f1 after the fix, with no failures or skips,
including late assignment, reused fields, panel reattachment, reference/display
consistency, and analysis freshness. Live English/Japanese switching retained
all 34 inspected object-field names and left avatar settings unchanged; Unity
compilation had no errors. All 12 distribution tests and release prerequisites
passed. This UI-only patch does not claim a new VRChat or package-client test.

Version `1.1.0` promotes the `1.1.0-beta.4` implementation unchanged to stable.
It includes measured per-mesh output controls, asynchronous FA-QEM count reuse,
bounded automatic budget fitting with rollback, background calculation status,
the green/yellow/gray protection cycle, and English/Japanese localization fixes.
The README now gives practical English/Japanese steps for holes and distorted
shapes, including surface-deviation tuning, bone-weight protection, and the
triangle-budget tradeoff. It also corrects the older description of guards
bypassed by No protection. No avatar settings or algorithm defaults change
between beta.4 and this stable release.

The unchanged implementation passed all 293 local Meshia EditMode tests in
Unity 2022.3.22f1 with no failures or skips for beta.4. All 12 distribution tests
and release prerequisites were rerun for 1.1.0. Release archives are checked
against the committed source and published feed checksums. Hosted Unity test
execution remains separate and can be skipped without license credentials.
The maintainer approved stable publication after live inspector use and a
successful tail-settings correction. No fresh 1.1.0 VCC/ALCOM upgrade or VRChat
validation is claimed. Existing stable and beta releases remain available.

Version `1.1.0-beta.4` adds a per-mesh protection cycle: green for geometry
and deformation protection, yellow for geometry-only or partial protection, and
gray for No protection. Gray explicitly bypasses shape, boundary, seam, FA-QEM
material-boundary, selected-bone, skinning, surface-deviation and face-flip guards.
Basic connectivity and finite-number checks remain. UV Loop Dissolve uses its
Blender fallback directly while unprotected. Saved geometry settings remain intact;
returning to green restores them and explicitly enables deformation protection.
Existing entries retain their protection settings, with former deformation-off
icons now yellow when geometry safeguards remain. Auto Adjust never disables
protection; applying a protection preset clears the bypass. Undo restores changes.

The control works for skinned and static meshes, with English/Japanese tooltips
and README guidance. FA-QEM is now named consistently in both languages, and the
Japanese Blender Decimate labels and help use Blender デシメート. Changing protection
requires a new Analyze Build before editing measured output. No protection may
create holes or damage appearance and deformation; arbitrary exact counts are not
guaranteed even in this mode.

All 293 Meshia EditMode tests passed in Unity 2022.3.22f1 with no failures or skips,
including all four algorithms, unprotected count-profile parity, matching NDMF
preview/build geometry, and the protection cycle with Undo. Live Unity compilation
has no errors and the maintainer confirmed the inspector behavior. All 12
distribution tests and release prerequisites passed. This prerelease does not
claim a fresh VRChat or package-client installation test. Stable `1.0.1` remains
available; disabling protection is an explicit per-mesh choice.

Version `1.1.0-beta.3` fixes language changes incorrectly marking the current
analysis out of date. Nested property drawers emit change notifications while
translating labels; the cascading inspector now checks whether serialized settings
actually changed before invalidating the result. Real protection and allocation
edits still invalidate measurements. Embedded mesh settings share the inspector's
language selector; a standalone options drawer retains its own selector.

All 61 relevant inspector/localization EditMode tests passed in Unity 2022.3.22f1,
with no failures or skips. Regression coverage confirms that switching English and
Japanese preserves measured results and cached inputs, while real protection edits
invalidate them. Standalone and embedded language controls are covered. Live Unity
compilation has no errors, and the maintainer confirmed the updated behavior.
All 12 distribution tests and release prerequisite checks passed. This patch
changes inspector behavior only; geometry algorithms, defaults, dependencies, and
saved avatar settings are unchanged. Stable `1.0.1` remains available.

Version `1.1.0-beta.2` speeds up repeated FA-QEM output edits by reusing triangle
counts recorded along the normal collapse sequence. Requests outside the cached
range trigger one asynchronous count-only measurement; changes to captured inputs
or protections invalidate the cache. Other algorithms retain per-request measurement.
Analyze Build can prepare allocations from valid cached measurements before its
first verification build, and use an isolated mesh change between verified builds
to estimate downstream effects. Complete NDMF builds still verify the final count;
failed fitting restores the starting allocations and never marks an estimate verified.

A compact spinner and "Calculating..." beside Triangle budget show queued and
running background calculations, including with the section collapsed. The label
and usage guidance are available in English and Japanese. Geometry protections,
package dependencies, and saved avatar settings are not changed by this update.

All 286 Meshia EditMode tests passed locally in Unity 2022.3.22f1 with no failures
or skips, including count-profile parity, fitting/rollback, and inspector tests.
Representative edited-avatar fitting completed in two full builds; cached count
lookups reduce repeated mesh work but do not make the full build instantaneous.
All 12 distribution tests and release prerequisite checks passed. Live editor
compilation and the indicator were checked. This prerelease does not claim a new
VRChat or package-client installation test. Stable `1.0.1` remains available.

Version `1.1.0-beta.1` introduces measured output controls for cascading avatar
budgets. After analysis, mesh rows show output triangles alongside the original
count. Editing an output count searches for a matching simplification request;
pending, stale, and unattainable results are distinguished without adding another
line to each mesh. Internal requests remain available in calculation details.
Per-mesh reduction tools measure possible savings before applying them, while
ordinary edits continue to redistribute the remaining budget with Auto Adjust.

Automatic fitting uses measured responses, bounds each run's reductions, and
restores the starting allocations when it cannot fit within those limits. It
does not relax mesh protections. FA-QEM now consistently defaults Maximum Surface
Deviation to `0.0005`; explicitly saved values, including zero, are retained.
The deviation control supports finer adjustments, and English/Japanese text and
README guidance describe the updated behavior.

All 269 EditMode tests passed locally in Unity 2022.3.22f1, with no failures or
skips. A representative full NDMF analysis completed below its requested triangle
limit without changing saved settings; the live inspector showed the measured
per-mesh output. All 12 distribution tests and release prerequisite checks passed.
This is a prerelease for further avatar testing, not a new VRChat or package-client
installation certification. Hosted Unity test execution is separate from these
local results. Stable `1.0.1` remains available.

Version `1.0.1` fixes Analyze Build immediately reporting "Out of date" after
build plugins record delayed Undo changes on temporary materials or animation
assets. Analysis completion flushes these records while build invalidation is
still suppressed; subsequent user edits continue to invalidate the result.
Mesh simplification algorithms, protection defaults, and saved avatar settings
are unchanged. All 28 inspector EditMode tests passed locally in Unity 2022.3.22f1,
including delayed build Undo and genuine settings-edit invalidation. The fix was
also confirmed in a live project that reproduced the issue. All 12 distribution
tests and release prerequisite checks passed.

Version `1.0.0` promotes the tested `1.0.0-beta.8` implementation unchanged. Only
the package version and release/installation documentation change. The 27 inspector
EditMode tests passed locally in Unity 2022.3.22f1 for that implementation; the live
editor compiled without errors. All 12 distribution tests and release prerequisite
checks passed again for stable packaging. Hosted Unity tests remain separate and
skip when license credentials are not configured.

Both client installation checks and the prior live VRChat validation are complete.
Triangle budgets remain targets; geometry protection can prevent further reduction,
and individual avatars still need animated visual checks and appropriate settings.


Version `1.0.0-beta.2` uses the current geometry-only implementation. New cascading
entries default to FA-QEM; existing algorithm selections are retained. Texture
baking, atlas generation, and persistent baking are not included. The other mesh
algorithms remain manually selectable, and FA-QEM does not automatically bypass
its guards by falling back when a target cannot be reached.

Local Unity 2022.3.22f1 validation passed 117/117 EditMode tests for this cleaned
source, with no failures or skips. Twelve distribution checks also passed. The
removed tests covered only the retired private benchmark utilities; algorithm
regression coverage is retained.

Version `1.0.0-beta.3` adds Japanese translations for the inspectors, FA-QEM and
skinning controls, algorithm selection, build analysis, and UV preview. Both
inspectors expose a language selector, and open controls update without changing
mesh settings. Five targeted Unity EditMode inspector tests passed, including
language switching, panel reattachment, algorithm selection, Undo, and numeric
limits. English and Japanese catalogs each contain 196 matching translation keys.
The geometry algorithms and default protection settings are unchanged from beta.2.

Version `1.0.0-beta.4` fixes a missing job dependency when Smart Link is disabled
and preserves source zero-area faces on meshes with deformation data. Such faces
can open during skinning or blend-shape animation, so their vertices are locked
even when optional border/seam protection is disabled. Static zero-area faces
can still be removed. English and Japanese documentation describes this behavior.
Local Unity 2022.3.22f1 validation passed 126/126 EditMode tests, with no failures
or skips. Hosted Unity tests explicitly skip when license credentials are absent;
that skip is not a passing Unity test result. Package CI remains independent.

Version `1.0.0-beta.5` adds optional joint-transition protection to FA-QEM, including
an adjacent ring of vertices around changes in dominant bone influence. New avatar
configurations use conservative defaults: per-mesh automatic bone-weight protection
for deforming meshes, joint protection, border/seam preservation, and a small surface
deviation limit. Existing saved settings and the core library default are retained.
The cascading inspector offers an undoable action to apply conservative defaults
to existing entries without changing their algorithms, targets, or enabled/fixed
states. Preview and build policy resolution agree, and English/Japanese controls
and documentation explain protection and target shortfalls.

Protection takes priority over the requested triangle target. These defaults do
not guarantee 70,000 triangles or eliminate every possible clothing intersection;
inspect animated poses and tune mesh budgets before uploading an avatar. A fresh
default configuration and an existing tuned configuration passed full local NDMF
builds, with the tuned configuration's serialized settings unchanged. Local Unity
2022.3.22f1 validation passed 94 distinct targeted EditMode tests across the final
regression runs. Twelve distribution tests also passed. This beta is the candidate
for final validation before a stable release; it remains a prerelease.

Version `1.0.0-beta.6` improves budget editing and makes deformation protection
an explicit choice for new avatar entries. New entries start with deformation
protection off; existing saved settings are preserved. Conservative and Aggressive
preset buttons apply broad protection or focus it on detected hands, hair, and
named face meshes. The aggressive selection is approximate and applies to whole
meshes. Neither preset relaxes border, seam, or surface-deviation guards. New
entries named `Body` (case-insensitive) start excluded; this is a naming convention,
not a guarantee of face detection.

Lowering a mesh slider or number field now keeps the savings instead of raising
other allocations. Auto Adjust only reduces other unlocked targets when needed;
the explicit Adjust button can redistribute spare budget. Locks, exclusions,
inspector refresh, and Undo are covered by regression tests. A deformation shortcut
beside each row's lock/cog shows configured options consistently. Compact budget
guidance replaces repeated preview warnings, with collapsible details and advice
for removing geometry hidden beneath clothing. English and Japanese UI and README
content cover the changes.

Local Unity 2022.3.22f1 validation passed 67 targeted EditMode tests, with no failures.
Twelve distribution tests passed. Triangle targets remain allocation goals: retained
geometry can exceed them even with deformation protection off, because other guards
remain active. This beta does not claim a guaranteed 70,000-triangle result or a new
live VRChat validation of the preset defaults.

Version `1.0.0-beta.7` restores two-way Auto Adjust against the requested
triangle budget: lowering one mesh raises other unlocked targets, and raising it
lowers them. The edited mesh and locked allocations are retained. Allocations
reduced to zero can recover when budget becomes available again. AAO and calibrated
estimates no longer change the allocation budget, including on Reset; excluded
meshes reserve their source triangle counts. Actual output can still exceed an
allocation when geometry guards prevent further reduction.

The compact Triangle budget panel shows allocations and one main result. A current
successful build takes priority, outdated results are subdued, and unverified
preview estimates are labeled. Missing preview counts are not replaced by targets.
Calculation details starts collapsed and retains intermediate counts and diagnostics.
Current overruns use amber; failed analyses use red. English/Japanese controls,
tooltips, documentation, and live count updates are included.

Local Unity 2022.3.22f1 validation passed 77 distinct targeted EditMode tests across
the final regression runs. Twelve distribution tests passed. The live editor
compiled without errors and the new summary was checked without changing saved
avatar settings. Hosted Unity test jobs remain separate and can skip when no
license is configured. This is a prerelease, not a new live VRChat visual validation.

Version `1.0.0-beta.8` hides inspector settings that the selected algorithm does
not use, in both cascading mesh entries and standalone components. Blender
Decimate retains bone-weight protection. UV Loop Dissolve exposes that protection
for its Blender fallback, with a localized explanation; loop removal uses its own
built-in guards. Original Meshia hides the unused deformation controls and shortcut.
Switching algorithms retains saved options, including through Undo and language changes.

Vertex-protection labels are now **Preserve Vertices Near Joints** and
**Lock Coincident Split Vertices**, with clearer tooltips. English and Japanese
inspector labels and README terminology are aligned, including FA-QEM parameters.
This release changes inspector presentation and documentation, not the decimation
algorithms or saved avatar allocations.

Local Unity 2022.3.22f1 validation passed all 27 inspector EditMode tests, including
algorithm switching, English/Japanese localization, preserved settings, and Undo.
The live editor compiled without errors. Twelve distribution tests passed.
This remains a prerelease; no new VRChat visual validation is claimed.

The public repository contains generic synthetic mesh, skinning, inspector,
serialization, and NDMF regression tests. Avatar-specific manual investigations,
external animation paths, private reports, and local dependency-patch claims are
not part of this release. Local Unity test results and package CI are separate
checks; VCC/ALCOM installation through the published feed remains a distinct
validation step.

If an older experimental version saved a persistent texture bake into your project,
restore the original assets with that version before updating. Removing the baker
does not reconstruct the originals.

## Build and hosting

Maintainers: follow the [release procedure](https://github.com/drcain1/Meshia.MeshSimplification/blob/main/RELEASE_PROCEDURE.md) for the complete publication and verification workflow.

Run `python .github/scripts/vpm.py pack` to prepare a local review ZIP in `dist/`.
Only package source, paired metadata, README, this migration guide, and license/port notices are included;
test harnesses, benchmarks, workflow files, repository instructions, and API doc
build outputs are excluded. No `.unitypackage` is published by this workflow.
The same command also builds a separate `-source.zip` containing the current source,
tests, build/release scripts, and documentation. Its `SOURCE_PROVENANCE.json` records
the reference commit, local-change status, package ZIP checksum, and source file
checksums. Local review archives include uncommitted work; published builds use
the release workflow's checked-out commit. Both ZIPs are attached to the release.

The Build Release workflow creates a draft under `meshia-kai-v<version>`
(historically `fork-v<version>` through `1.4.0-beta.2`) after its release
gate passes. Inspect its package before publishing. Publishing triggers Build Docs,
which builds API docs and a `/vpm/` listing/installation page together. Enable Pages
with GitHub Actions as its source before the first deployment. This uses the current
repository's single Pages site, avoiding competing deployments.

The listing builder reads published releases only, skips inherited upstream assets
and drafts, validates package identity/tag/version/prerelease flags, and computes
`zipSHA256` from the actual downloaded package ZIP. It keeps all matching published
versions, including betas. A failed download or invalid fork release fails deployment
instead of publishing an incomplete listing. Do not edit or replace release ZIPs
after publication; ship a new version.

For offline review, run `python .github/scripts/vpm.py listing --empty --out dist/vpm`.
This creates an empty feed and page without claiming that any package is available.
