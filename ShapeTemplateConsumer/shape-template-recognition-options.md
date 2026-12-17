# 形状模板识别配置

`.dctemplate.zip` 根目录的 `recognition-options.json` 保存导出时的配置快照，与 `model.yml`、`parameters.json` 独立。包结构见[压缩包格式说明](shape-template-file-format.md)。

```json
{
  "minimumAngle": -180,
  "maximumAngle": 180,
  "angleStep": 15,
  "minimumScale": 1,
  "maximumScale": 1,
  "scaleStep": 0.25,
  "minimumSimilarity": 60,
  "duplicateOverlap": 0.3
}
```

八个字段全部必填，名称区分大小写，数值必须为有限 JSON number（不能用字符串代替）；文件须非空且不超过 64 KiB。

| 字段 | 含义与校验 |
| --- | --- |
| `minimumAngle`、`maximumAngle` | 训练角度范围，单位度；最小值不大于最大值。 |
| `angleStep` | 训练角度步长，单位度；必须大于 0。 |
| `minimumScale`、`maximumScale` | 训练倍率范围；均大于 0，最小值不大于最大值。 |
| `scaleStep` | 训练倍率步长；必须大于 0。 |
| `minimumSimilarity` | 检测最低相似度，范围 0–100（含端点）。 |
| `duplicateOverlap` | 重叠候选去重阈值，范围 0–1（含端点）。 |

角度/倍率范围和步长只记录训练设置。实际可识别的离散姿态来自 `model.yml` 的 `poses`，消费端不会据此重新训练、扩充姿态或替换模型。

会话 `RecognitionOptions` 保留这八项值。所有检测入口在未显式传入 `ShapeDetectionOptions` 时，将 `minimumSimilarity` 用作 `MinimumScore`、`duplicateOverlap` 用作 `MaximumOverlap`；显式传入选项对象则整体使用该对象，不逐字段合并。物理宽度、`d`、`f` 和 `k0` 仍只从 `parameters.json` 读取，不受识别配置影响。

兼容没有该文件的旧两文件包：`RecognitionOptions` 为 `null`，不推测训练设置，检测默认值保持 `60` / `0.3`。如果文件存在但缺字段、格式或范围无效，则拒绝加载，不静默使用默认值。

此配置可交接 DICE 导出时的数值设置，但不同引擎的相似度评分和重叠去重语义可能不同，不能保证跨引擎结果完全一致。
