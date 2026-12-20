# C#から呼び出す

Meshiaの中核的なAPIは全て[`MeshSimplifier`](~/api/MeshiaKai.MeshSimplification.MeshSimplifier.html)を通じて提供されます。

`MeshSimplifier`には`static`メソッドで提供されるステートレスAPIと、より高度なシナリオ向けのステートフルAPIがあります。

## ステートレスAPI

```csharp

using MeshiaKai.MeshSimplification;

Mesh simplifiedMesh = new();

// 非同期API

await MeshSimplifier.SimplifyAsync(originalMesh, target, options, simplifiedMesh);

// 同期API

MeshSimplifier.Simplify(originalMesh, target, options, simplifiedMesh);

```

## ステートフルAPI

複数フレームをまたいで非同期で処理を行う場合、`Allocator.Persistent`を使用してください。
1フレーム以内に処理が終わる場合でも、`Allocator.TempJob`を用いる必要があります。(`Allocator.Temp`は使えません)

1. `MeshSimplifier`のインスタンスを作る

2. [`MeshSimplifier.ScheduleLoadMeshData`](~/api/MeshiaKai.MeshSimplification.MeshSimplifier.html#MeshiaKai_MeshSimplification_MeshSimplifier_ScheduleLoadMeshData_Mesh_MeshData_MeshiaKai_MeshSimplification_MeshSimplifierOptions_JobHandle_)でメッシュの読み込みをスケジュールする

3. [`BlendShapeData.GetMeshBlendShapes`](~/api/MeshiaKai.MeshSimplification.BlendShapeData.html#MeshiaKai_MeshSimplification_BlendShapeData_GetMeshBlendShapes_Mesh_AllocatorManager_AllocatorHandle_)でメッシュのブレンドシェイプを読み込む

4. [`MeshSimplifier.ScheduleSimplify`](~/api/MeshiaKai.MeshSimplification.MeshSimplifier.html#MeshiaKai_MeshSimplification_MeshSimplifier_ScheduleSimplify_Mesh_MeshData_NativeList_MeshiaKai_MeshSimplification_BlendShapeData__MeshiaKai_MeshSimplification_MeshSimplificationTarget_JobHandle_)
でメッシュの軽量化をスケジュールする

5. [`MeshSimplifier.ScheduleWriteMeshData`](~/api/MeshiaKai.MeshSimplification.MeshSimplifier.html#MeshiaKai_MeshSimplification_MeshSimplifier_ScheduleWriteMeshData_Mesh_MeshData_NativeList_MeshiaKai_MeshSimplification_BlendShapeData__Mesh_MeshData_NativeList_MeshiaKai_MeshSimplification_BlendShapeData__JobHandle_)でメッシュの情報を書き出す

4~5を繰り返すことで一つのメッシュの複数のLODを生成することができます。


Unity エディター上で Read/Write が無効なメッシュを軽量化する場合は [`EditorMeshSimplifier`](~/api/MeshiaKai.MeshSimplification.Editor.EditorMeshSimplifier.html) を使用してください。FA-QEM の補助入力（有効なブレンドシェイプ・頂点ごとの許容誤差上限・サンプル済み曲げポーズ）は [`FaQemInputs`](~/api/MeshiaKai.MeshSimplification.FaQemInputs.html) で渡せます。

[`MeshSimplifier.SimplifyAsync`](~/api/MeshiaKai.MeshSimplification.MeshSimplifier.html#MeshiaKai_MeshSimplification_MeshSimplifier_SimplifyAsync_Mesh_MeshiaKai_MeshSimplification_MeshSimplificationTarget_MeshiaKai_MeshSimplification_MeshSimplifierOptions_Mesh_System_Threading_CancellationToken_)の実装や、[テストコード](https://github.com/RamType0/Meshia.MeshSimplification/blob/d2ab9e170db6f7c6bbf693dd205415178a06c857/Runtime/Tests/MeshSimplifierTests.cs#L42)も参考になるでしょう。
