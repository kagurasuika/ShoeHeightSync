# 开发指南

写给接手的开发者和 AI Agent。读完这一页就能开始改；想知道某个做法的理由，看 [decisions.md](decisions.md)。

## 30 秒概览

- 这是一个 Unity 编辑器插件，没有代码会进到游戏里。上传模型时由 NDMF 调用，在**模型副本**上生成动画层。
- 输入是模型上的 `ShoeHeightConfig`：每双鞋低于地面多少毫米，哪双是主鞋。
- 输出是抬高了的骨架和视角球，加上 FX 层和 Base 层里几个 `ShoeHeight …` 动画层。
- 主鞋靠上传时的静态调整；其他鞋靠游戏里的动画层，并用 Temporary Pose Space 移动视角。
- 最重要的未知数：**2.0 还没有 VRChat 客户端的实测记录**。改动画层之前，先看[待办](#待办)第一条。

## 搭环境

1. 用 VCC 或 ALCOM 新建一个 Avatar 项目（Unity 2022.3.22f1）。
2. 安装 Modular Avatar 1.17 以上，再安装 Av3 Emulator（`lyuma.av3emulator`，运行模式检查要用；没装时那部分代码自动不编译）。单元测试需要 Package Manager 里的 Test Framework。
3. 把仓库的 `Assets/ShoeHeightSync` 和 `Assets/ShoeHeightSync.Dev` 放进项目的 `Assets`。连同 `.meta` 一起放，里面的 ID 不能变。
4. 菜单 **Tools → 鞋底高度同步 开发 → 创建测试人偶**。得到一个方块人，带三套鞋（10、25、60 mm）和换装菜单，不需要任何模型。

开发时用过的版本：VRChat SDK 3.10.4、Modular Avatar 1.18.1、NDMF 1.14.4、Av3 Emulator 3.4.13。

## 代码地图

```
Assets/ShoeHeightSync/            安装包的全部内容
  Runtime/ShoeHeightConfig.cs     存在模型上的设置（鞋子列表、主鞋、调整方式）。唯一的数据格式
  Editor/BuildPass.cs             NDMF 入口。校验、主鞋、FX 层（哪双鞋可见 → 第几档高度）
  Editor/Raise.cs                 Base 层：抬高身体、定住头部、移动视角、给其他工具让路
  Editor/Footwear.cs              找脚骨、找鞋、量鞋底。Baker 负责烘焙网格
  Editor/OutfitState.cs           推算「穿上某件衣服时」哪些物体和形态键是开的（只读，不改场景）
  Editor/Setup.cs                 创建子对象、重新检测、找差异、菜单位置
  Editor/Preview.cs               对比图的渲染
  Editor/Window.cs                界面
  使用说明.md                      随安装包的简要说明
Assets/ShoeHeightSync.Dev/        只给开发用，不进安装包
  Editor/Mannequin.cs             用代码生成的测试人偶
  Editor/PlayProbe.cs             运行模式里自动换装并判断结果
  Editor/Batch.cs                 不开窗口运行上面的检查，给脚本和 Agent 用
  Tests/ShoeHeightTests.cs        单元测试
tools/pack.py                     不开 Unity 就能打出 .unitypackage
```

## 一次上传里发生了什么

```mermaid
flowchart TD
  A["Resolving 阶段，在 Modular Avatar 之前<br/>BuildPass.Verify"] --> B["和场景里的设置比对，有变化就提醒"]
  B --> C["StandOnMainShoe：放一个 MA Floor Adjuster<br/>骨架和视角球抬高到主鞋的高度"]
  C --> D["登记三个本地参数 Level / Busy / Lost"]
  D --> E["MA、VRCFury 等处理完换装"]
  E --> F["Optimizing 阶段，在 AAO 之前<br/>BuildPass.Execute"]
  F --> G["Builder.Visibility：找出控制每双鞋显隐的曲线<br/>复制成动画参数"]
  G --> H["LevelLayer（FX）：可见的鞋里最高的一双 → Level"]
  H --> I["Raise.Install（Base）：Level → 身体高度和视角"]
  I --> J["删掉 ShoeHeightConfig"]
```

必须在 MA 和 VRCFury 之后：那时换装的动画才齐全。必须在 AAO 之前：它会合并物体和动画。

## 参数

所有名字都以 `ShoeHeightSync` 开头。只有开关本身同步，占 1 bit。

| 参数 | 类型 | 谁写 | 含义 |
|---|---|---|---|
| `ShoeHeightSync` | Bool，同步 | 菜单 | 总开关 |
| `/Level` | Int，本地 | FX `ShoeHeight Level` | 第几档高度，0 = 主鞋高度 |
| `/Busy` | Bool，本地 | 其他工具的状态（`WatchOthers` 加的驱动） | 别的工具正占用视角 |
| `/Lost` | Bool，本地 | 同上 | 别的工具清掉了视角，需要重新设置 |
| `/OnN`、`/ShoeN`、`/Ready`、`/One`、`/Worn` | Float，FX 内部 | 动画曲线 | 物体显隐 → 每双鞋是否可见 |
| `/Up`、`/Latched`、`/Held`、`/Count`、`/Hold`、`/Clock` | Base 内部 | 见下 | 移动视角的流程用 |

`/Level`、`/Busy`、`/Lost` 登记在表情参数里（不同步），因为要在 FX 和 Base 两个动画控制器之间传递。

## 游戏里的动画层

**FX**

- `ShoeHeight Signals`：把物体的显隐变成 0/1 参数。加载后的前 0.5 秒不动作，让 VRChat 先按上传时的样子测量模型。
- `ShoeHeight Level`：最高的可见鞋获胜，用参数驱动写 `Level`。`TrackingType` 大于 3（有追踪器）时改为打开对应的缩放物体，`Level` 写 0。

**Base**（在 `Raise.cs`）

- `ShoeHeight Upright`：平时跟随 `Upright`；`Latched` 为真时保持旧值。视角移动后 `Upright` 会跟着变，所以要先记住。
- `ShoeHeight View`：只对穿戴者本人运行的流程，见下图。
- `ShoeHeight Pose`：只有「空」和「站姿」两个状态，由 `Hold` 控制，负责把头定在准确高度。
- `ShoeHeight Body`：加法层，按 `Level` 改 `RootT.y`。所有人的客户端都运行。

```mermaid
stateDiagram-v2
  state "Default view" as Idle
  state "Hold head" as Freeze
  state "Move view A / B" as Move
  state "Track again" as Release
  state "View N" as Held
  state "Seat or pose tool" as Away
  [*] --> Loading
  Loading --> Idle: 1.5 秒，且是本人
  Idle --> Settle: 站稳，且 Level 不为 0
  Settle --> Idle: 动了
  Settle --> Latch: 0.25 秒
  Latch --> Freeze: 记住 Upright 和 Level
  Freeze --> Move: 0.3 秒，头停稳
  Move --> Release: 连续进入 14 次
  Release --> Held: 放开头
  Held --> Clear: Level 变了，视角被清掉，或蹲下
  Held --> Away: 坐下，或其他工具占用
  Away --> Clear: 结束
  Clear --> Idle: 视角还原
```

## 不能破坏的规则

改之前先看这里。每一条都对应踩过的坑，或者用户明确的要求。

1. **场景里的模型不能被改动**。只能新增「鞋底高度同步」这一个子对象，其他一切只在构建副本里做。
2. **不要把缩放骨架当成主要做法**。用户用过 1.0 后明确否定了它。
3. **`ShoeHeight Pose` 只能有两个状态**。一层播过人形姿势后，再经过第二个空状态，Unity 会把身体写回默认值，人物塌到地面。
4. **加法动画必须带至少一条肌肉曲线**，否则 Unity 忽略它的 `RootT.y`，人物不会升高。现在用的是值为 0 的 `Spine Front-Back`。
5. **`Pose` 层的状态要带 StateMachineBehaviour**。AAO 会把简单的两状态层合成混合树（`ShoeHeight Upright` 就被合并了，不影响功能）；这一层如果被合并，预计会触发第 3 条。带行为的状态不会被合并。
6. **只动画物体开关，不动画约束的权重**。VRChat 的镜子副本不复制约束设置。
7. **清楚地区分本人和所有人**：`View` 层只在 `IsLocal` 时运行；`Level` 和 `Body` 在所有客户端运行。
8. **不要改 `.meta` 里的 ID，也不要改 `ShoeHeightConfig` 的字段名**。改了之后，旧模型上的设置会丢失。新字段要有合理的默认值，让旧设置能直接升级。
9. **参数类型可能被别的工具改掉**。写转换条件要用 `When.Is / Above / Below`，不要直接写 `AnimatorCondition`。
10. **同步参数很贵**，总共只有 256 bit。新功能优先用本地参数。

## 测试

改完按顺序做，前两步不需要 VRChat。

### 1. 单元测试

Unity 里打开 **Window → General → Test Runner → EditMode**，运行 `ShoeHeightSync.Tests`。命令行（先关掉编辑器）：

```
Unity.exe -batchmode -projectPath <项目> -runTests -testPlatform EditMode -assemblyNames ShoeHeightSync.Tests -testResults results.xml -logFile unity.log
```

覆盖测量、重新检测、构建结果、每档高度是否精确，以及「放开头之后身体不会塌」。

### 2. 运行模式检查

单元测试里参数驱动和追踪控制不会执行，所以改了 `Raise.cs` 一定要做这一步。需要 Av3 Emulator。

1. 创建测试人偶，用工具检测一次鞋子。
2. 在场景里建一个空物体，加上 `LyumaAv3Emulator` 组件，进入 Play。
3. 菜单 **Tools → 鞋底高度同步 开发 → 运行模式：逐套换装并记录**。约 45 秒，结果在 Console 和 `Library/ShoeHeightSync/probe.txt`，最后一行是 `PASS` 或 `FAIL`。

也可以不开窗口，一条命令跑完上面三步。退出码 0 是通过，1 是失败，2 是没跑起来。**不要加 `-quit`**，它会自己退出：

```
Unity.exe -batchmode -projectPath <项目> -executeMethod ShoeHeightSync.Dev.Batch.Probe -logFile probe.log
```

建议在只装了必要插件的干净项目里跑。构建时会执行项目里所有的 NDMF 插件，有的插件在无界面模式下会报错并中断构建（例如 Light Limit Changer）。

换成真实模型时，用代码调用。第一项必须是主鞋，毫米数是和主鞋的差：

```csharp
ShoeHeightSync.Dev.PlayProbe.Run("模型物体名", "换装参数名", (0, "主鞋", 0f), (1, "靴子", 15f));
```

正常的输出是这样（测试人偶）：

```
step                 level  hips mm  mirror  lowest   view mm  verdict
Sneakers                 0        0       0       0         0  ok
Boots                    2    +15.0   +15.0       0     +13.3  ok
PlatformHeels            1    +50.0   +50.0      15     +48.3  ok
Barefoot                 3    -10.0   -10.0     -10     -11.7  ok
```

`hips` 和 `view` 是身体和视角比主鞋高多少，`mirror` 是别人和镜子里看到的高度。`lowest` 是过程中身体最低的位置，站着时低于 -100 会判为 `FELL`，也就是塌到地面了。

### 3. 客户端检查

模拟器没有 VRChat 的 IK，视角移动只有客户端能证明。按[教程第 5 节](tutorial.md#5-进游戏检查)逐项看，桌面、半身、全身各一遍，并请另一个人看。

## 打包和发布

1. 在 `CHANGELOG.md` 顶部加上新版本。
2. 提交并推送。
3. 打包并发布：

```
python tools/pack.py 2.0.2
gh release create v2.0.2 dist/ShoeHeightSync-2.0.2.unitypackage --title "v2.0.2" --notes "……"
```

安装包文件名只用英文，GitHub 会去掉附件名里的中文。

发布前在一个干净项目里导入一次，确认能编译；再覆盖导入到装过旧版的项目，确认鞋子设置还在。

## 想改某个功能，从哪里下手

| 想改 | 看这里 |
|---|---|
| 头定住的时间太长 | `Raise.cs` 的 `Enters`、`Hold head` 的 0.3 秒、`Settle` 的 0.25 秒。缩短后要在客户端确认视角还能稳定更新 |
| 判定蹲下的高度 | `Raise.cs` 的 `LowUpright`、`StandingUpright` |
| 有的鞋识别不到 | `Footwear.cs` 的 `ShoeName`、`LegwearName` 正则，以及 `Scan` |
| 鞋底高度测得不准 | `Footwear.cs` 的 `SoleY`：只取脚骨权重过半、并且在脚附近的顶点 |
| 预览里衣服状态不对 | `OutfitState.cs`。目前只理解 MA 的换装，其他方式退回到「把父物体都打开」 |
| 支持新的换装方式 | 多半不用改。`Builder.Signal` 读的是最终动画曲线，只要是物体开关就行 |
| 界面、文案 | `Window.cs`；构建时的提示在 `BuildPass.cs` 的 `Report` |
| 全身追踪的缩放补足 | `BuildPass.Install` 里的 `sizes`，`LevelLayer` 里的 `split` |

## 待办

按重要性排列。

1. **客户端实测**。2.0 在模拟器里全部通过，但视角移动依赖 VRChat 的 IK。需要确认：
   - 换鞋后视角是否跟上，高度差多少
   - 14 次进入姿势空间是否够稳，能不能减少
   - 视角移动后 `Upright` 的变化是否影响蹲下判定
   - 远端玩家看到的脚是否贴地
2. **跳舞时按主鞋高度站立**。Action 层会盖住 Base 层的抬高。可以考虑在 Action 的状态上也加偏移，但要小心和舞蹈自带的位移叠加。
3. **全身追踪**。等 VRChat 修复姿势空间，就可以去掉缩放补足：删掉 `split` 分支即可。
4. **视角有 0.4 到 1.7 mm 的误差**，察觉不到，适合拿来练手。定住头部时头骨高度是准的，但头低了约 1°，而视角球在头骨前方。预计在 `Raise.StandingPose` 的校正循环里，把头骨的朝向也一起校正（改 `bodyRotation`）就能消除。
5. **预览读取 VRCFury 的换装状态**，这样有形态键联动的鞋会量得更准。
6. **多语言**。界面和提示都是中文，直接写在代码里。
7. **VPM 仓库**，让 VCC 可以直接安装和更新。

如果客户端实测证明移动视角不可靠，最稳的替代方案是：每种鞋高各上传一个模型，每个模型都用主鞋的静态做法。代价是换鞋等于换模型。
