# Fork distribution license

This fork's combined source distribution is offered under the GNU General Public
License, version 2 or (at your option) any later version (GPL-2.0-or-later).
See [the full GPL version 2 text](Licenses/GPL-2.0.txt).

Original Meshia contributions by Ram.Type-0 retain their MIT license and copyright
notice, reproduced unchanged in [UPSTREAM-MIT.txt](Licenses/UPSTREAM-MIT.txt).
Those original contributions remain available under MIT independently; this fork's
combined distribution must not be represented as MIT-only.

Several components and simplification techniques are adapted from
[touma-tw/Meshia.MeshSimplification](https://github.com/touma-tw/Meshia.MeshSimplification),
whose MIT license and copyright notice (`Copyright (c) 2026 touma-tw`) are
retained in [TOUMA-MIT.txt](Licenses/TOUMA-MIT.txt):

- **UV attribute quadric** (`Runtime/FaQem/FaQemUvQuadric.cs`,
  `Runtime/Tests/FaQemUvQuadricTests.cs`): adapted from commit
  `ed01f0b9b9f0f049d3e899c11c977bc70d0ebbc5` (4.1.0), extended with double
  precision, normalized coordinates, a combined geometry/UV solve, UV safety
  checks, tangent rebuilding, and FA-QEM integration.
- **Hair-strand preservation** (`Ndmf/Editor/HairStrandProtection.cs`,
  `Runtime/PerVertexImportanceWeights.cs`, and the strand-tip quadrics and
  `WouldBreakStrand` guard in `Runtime/Jobs/SimplifyJob.FaQem.cs`): multi-view
  depth visibility, local strand-width weighting, tip quadrics, tuned
  parameters, and strand-break checks adapted for FA-QEM from
  `HairConstraints.cs`, `StrandWidths.cs`, `HairStrandJobs.cs`, and
  `SimplifyJob.cs` at commit `4e8e251a2e8845e9987eb6285eecf5a3606924e6` (4.2.7).
- **PhysBone / DynamicBone swinging poses and bent-pose QEM**
  (`Ndmf/Editor/HumanoidPoseSampler.cs`): swinging-bone curl pose sampling
  adapted from `SwingingBones.cs` at commit
  `29596ac02f46b524b8be5debebbe964d4a893688` (4.3.0; `6de2aab2076125f64c3254af6b12d704a001de33`),
  and bent humanoid pose sampling modeled on `PoseSampler.cs` at commit
  `352e7b655b04a933dbdc59bf1554195aeac4dbe8` (4.2.1), adapted to skinning-matrix
  FA-QEM pose quadrics with Modular Avatar `MergeArmature` bone mapping.
- **Cross-layer clipping prevention** (`Ndmf/Editor/LayerProximityProtection.cs`):
  inter-layer proximity deviation cap design and initial parameters adapted for
  FA-QEM's `FaQemSurfaceEnvelope` from `LayerProximityWeights.cs` at commit
  `c39a5f2ce1a6ba8b70e1fb21f743460abc66ce6f` (4.2.1).
- **Synchronized seam-group collapse and open-border separation**
  (`Runtime/FaQem/FaQemSeamGroups.cs`, `Runtime/Jobs/SimplifyJob.FaQem.cs`):
  seam-partner welding and true open-border separation concepts adapted for
  FA-QEM from `CollectSeamPartnersJob.cs` at commit
  `374c3bd17d5f6dddf1db35e8a6db6315a77ae611` (4.2.1).
- **Settings migration tool** (`Ndmf/Editor/SettingsMigrationTool.cs`): modeled
  on `SettingsMigrationTool.cs` at commit
  `7bb60c27286298e3b96251cb87dd497a3fcdfda2` (4.2.3), extended for Meshia Kai's
  FA-QEM, Protected Areas, hidden serialized fields, Prefab safety, and EN/JA
  localization.

The Blender-derived code and adaptations carry GPL-2.0-or-later terms. See
[BLENDER_PORT_NOTICE.md](BLENDER_PORT_NOTICE.md) for source attribution and changes.
Fork contributions by DrCain are distributed under GPL-2.0-or-later.

This license notice does not relicense Unity, VRChat, or any other external dependency,
and does not grant a linking exception on behalf of Blender's copyright holders.
Review external dependency compatibility before distributing compiled combinations.
The prepared release contains source rather than compiled assemblies.
