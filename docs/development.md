# 开发指南

写给接手的开发者和 AI Agent。读完这一页就能开始改；想知道某个做法的理由，看 [decisions.md](decisions.md)。

## 30 秒概览

- 这是一个 Unity 编辑器插件，没有代码会进到游戏里。上传模型时由 NDMF 调用，在**模型副本**上生成动画层。
- 输入是模型上的 `ShoeHeightConfig`：每双鞋低于地面多少毫米，哪双是主鞋。
- 输出是抬高了的骨架和视角球，加上 FX 层和 Base 层里几个 `ShoeHeight …` 动画层。
- 主鞋靠上传时的静态调整；其他鞋靠游戏里的动画层，并用 Temporary Pose Space 移动视角。
- 最重要的未知数：**VR 半身和全身的客户端表现仍需验证**。改动画层之前，先看[待办](#待办)第一条。

## 搭环境

1. 用 VCC 或 ALCOM 新建一个 Avatar 项目（Unity 2022.3.22f1）。
2. 安装 Modular Avatar 1.17 以上，再安装 Av3 Emulator（`lyuma.av3emulator`，运行模式检查要用；没装时那部分代码自动不编译）。单元测试需要 Package Manager 里的 Test Framework。
3. 把仓库的 `Assets/ShoeHeightSync` 和 `Assets/ShoeHeightSync.Dev` 放进项目的 `Assets`。连同 `.meta` 一起放，里面的 ID 不能变。
4. 菜单 **Tools → 鞋底高度同步 开发 → 创建测试人偶**。得到一个方块人，带三套鞋（10、25、60 mm）和换装菜单，不需要任何模型。

开发时用过的版本：VRChat SDK 3.10.4、Modular Avatar 1.18.1、NDMF 1.14.4、Av3 Emulator 3.4.13。

## 代码地图

```
Assets/ShoeHeightSync/            安装包的全部内容
  Runtime/ShoeHeightConfig.cs     存在模型上的设置（鞋子列表、主鞋、菜单引用）。唯一的数据格式
  Editor/BuildPass.cs             NDMF 入口。校验、主鞋、FX 层（哪双鞋可见 → 第几档高度）
  Editor/Raise.cs                 Base 层：抬高身体、让视角跟随、给其他工具让路
  Editor/Footwear.cs              找脚骨、找鞋、量鞋底。Baker 负责烘焙网格
  Editor/OutfitState.cs           推算「穿上某件衣服时」哪些物体和形态键是开的（只读，不改场景）
  Editor/Setup.cs                 创建子对象、重新检测、找差异、菜单位置
  Editor/Preview.cs               对比图的渲染
  Editor/Window.cs                界面
  Editor/Ui.cs                    三语文案和本机语言偏好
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
| `/Level` | Int，本地 | FX `ShoeHeight Apply` | 鞋高档位，0 = 主鞋高度 |
| `/Busy`、`/Lost` | Bool，本地 | 外部姿势空间状态附加的参数驱动 | 其他工具占用 / 已退出 |
| `/OnN`、`/ShoeN`、`/Ready`、`/One`、`/Worn`、`/StableShoe` | Float，FX 内部 | 动画曲线 | 可见性和稳定候选 |
| `/ViewLevel`、`/ViewOwned`、`/Clock` | Base 内部 | `ShoeHeight View` | 本地视角的档位、归属和计时 |
| `/DesktopSeen`、`/Desktop/*` | Base 内部 | 视角驱动、同步层 | 上一次采样姿势与当前姿势权重 |

`/Level`、`/Busy`、`/Lost` 需要跨控制器传值，只登记为本地参数。

## 游戏里的动画层

**FX**：`ShoeHeight Signals` 在加载 0.5 秒后读取显隐。`ShoeHeight Level` 选择最高的可见鞋，候选稳定约 150 ms 后，`ShoeHeight Apply` 才切换高度或缩放物体。有可用的缩放补偿且 `TrackingType` 大于 3 时，走全身追踪分支，`Level` 为 0。

**Base**（`Raise.cs`）：

- `ShoeHeight To floor` 和 `ShoeHeight From floor` 同步主动作层，只对根应用相反的旋转，把 `ShoeHeight Body` 的加法位移保持在竖直方向。身体过渡 0.18 秒。
- `ShoeHeight Desktop weights` 仅在 `Standing`、`Crouching`、`Prone` 各有一个且 `Upright` 为 Float 时生成。只读取权重，不复制原状态行为。
- `ShoeHeight View` 在本地按档位变化采样头部，既不接管头和髋部追踪，也不写 `Upright`。桌面输入变化时，仅在持有视角且其他工具未占用时释放旧视角。等最终姿势权重超过 0.999，再经过一次 Animator 求值，确认姿势和档位未变后采样。VR 不因姿势变化走此路径。
- 保留外部工具进入和退出 Temporary Pose Space 的行为，附加本地驱动观察它们。`Busy` 时让出视角，`Lost` 时放弃旧归属，不替其他工具发送退出。

## 不能破坏的规则

改之前先看这里。每一条都对应踩过的坑，或者用户明确的要求。

1. **场景里的模型不能被改动**。只新增 `ShoeHeightSync` 配置及开关；旧名称迁移需要用户主动点击，其他一切只在构建副本里做。
2. **不要把缩放骨架当成主要做法**。用户用过 1.0 后明确否定了它。
3. **换鞋不能改变姿势**。不能把 VR 的 `Upright` 波动当成重新采样请求。桌面 C/Z 需要核对最终动作权重。
4. **加法动画必须带至少一条肌肉曲线**，否则 Unity 忽略它的 `RootT.y`，人物不会升高。现在用的是值为 0 的 `Spine Front-Back`。
5. **不要在同步层重复原状态行为**，否则其他工具的参数驱动也会重复执行。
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

覆盖测量、重新检测、构建结果、每档高度是否精确，以及「换鞋不改变姿势」「头显高度变化不会触发视角重设」。

### 2. 运行模式检查

单元测试里参数驱动和追踪控制不会执行，所以改了 `Raise.cs` 一定要做这一步。需要 Av3 Emulator。

1. 创建测试人偶，用工具检测一次鞋子。
2. 在场景里建一个空物体，加上 `LyumaAv3Emulator` 组件，进入 Play。
3. 菜单 **Tools → 鞋底高度同步 开发 → 运行模式：逐套换装并记录**。约 1 分钟，结果在 Console 和 `Library/ShoeHeightSync/probe.txt`，最后一行是 `PASS` 或 `FAIL`。

也可以不开窗口，一条命令跑完上面三步。退出码 0 是通过，1 是失败，2 是没跑起来。**不要加 `-quit`**，它会自己退出：

```
Unity.exe -batchmode -projectPath <项目> -executeMethod ShoeHeightSync.Dev.Batch.Probe -logFile probe.log
```

建议在只装了必要插件的干净项目里跑。构建时会执行项目里所有的 NDMF 插件，有的插件在无界面模式下会报错并中断构建（例如 Light Limit Changer）。

换成真实模型时，用代码调用。第一项必须是主鞋，毫米数是和主鞋的差：

```csharp
ShoeHeightSync.Dev.PlayProbe.Run("模型物体名", "换装参数名", false, (0, "主鞋", 0f), (1, "靴子", 15f));
```

`Run` 的第三个参数是是否模拟 VR 半身。默认菜单检查桌面；VR 检查请传 `true`。输出中：

- `hips`、`view`：身体和视角比主鞋高多少。`mirror` 是镜像副本的高度。
- `moves` 是观察到的视角位置变化次数，`sets` 是从未持有视角变为持有的次数。桌面切换姿势允许释放并重新采样；VR 只改变头显高度时两者应为 0。
- `dip`：身体超出新旧高度范围多少，也就是抖动。`turn`：姿势转了多少度。两个都应该是 0。
- `lowest`：过程中身体最低的位置，站着时低于 -100 会判为 `FELL`，也就是塌到地面了。
- 日志中的 `idle animation` 是站立待机动画里眼睛的位置和视角球的差。其他鞋的视角以动画里的头为准，所以会带上这个差，见[决策记录](decisions.md#21-换鞋不再摆姿势)。

### 3. 客户端检查

模拟器没有 VRChat 的 IK，视角移动只有客户端能证明。按[教程第 5 节](tutorial.md#5-进游戏检查)逐项看，桌面、半身、全身各一遍，并请另一个人看。

## 打包和发布

1. 在 `CHANGELOG.md` 顶部加上新版本。
2. 提交并推送。
3. 打包并发布：

```
python tools/pack.py 2.2.0
gh release create v2.2.0 dist/ShoeHeightSync-2.2.0.unitypackage --title "v2.2.0" --notes "……"
```

安装包文件名只用英文，GitHub 会去掉附件名里的中文。

发布前在一个干净项目里导入一次，确认能编译；再覆盖导入到装过旧版的项目，确认鞋子设置还在。

## 想改某个功能，从哪里下手

| 想改 | 看这里 |
|---|---|
| 换鞋时升降的快慢 | `Raise.cs` 的 `Blend`，以及 `BuildPass.cs` 的候选稳定计时 |
| 桌面姿势判断 | `Raise.cs` 的 `DesktopSignals` 和 `Request`，只用于桌面重采样 |
| 有的鞋识别不到 | `Footwear.cs` 的 `ShoeName`、`LegwearName` 正则，以及 `Scan` |
| 鞋底高度测得不准 | `Footwear.cs` 的 `SoleY`：只取脚骨权重过半、并且在脚附近的顶点 |
| 预览里衣服状态不对 | `OutfitState.cs`。目前只理解 MA 的换装，其他方式退回到「把父物体都打开」 |
| 支持新的换装方式 | 多半不用改。`Builder.Signal` 读的是最终动画曲线，只要是物体开关就行 |
| 界面、文案 | `Window.cs` 和 `Ui.cs`；构建时的提示由 `BuildPass.cs` 的 `Report` 输出 |
| 全身追踪的缩放补足 | `BuildPass.Install` 里的 `sizes`，`LevelLayer` 里的 `split` |

## 待办

按重要性排列。

1. **2.1.2 的客户端实测**。尤其需要确认：
   - 换鞋时视角是否平滑跟上
   - SteamVR 切换坐姿/站姿、OVR 调整高度后是否还会来回升降
   - 蹲下、趴下再站起来，视角是否保持
   - 远端玩家看到的脚是否贴地
2. **跳舞时按主鞋高度站立**。Action 层会盖住 Base 层的抬高。可以考虑在 Action 的状态上也加偏移，但要小心和舞蹈自带的位移叠加。
3. **全身追踪**。等 VRChat 修复姿势空间，就可以去掉缩放补足：删掉 `split` 分支即可。
4. **其他鞋的视角带着待机动画的偏差**（数值见决策记录）。身体和视角彼此一致，只是和主鞋相比差这么多。要消除它就得在移动视角时改变姿势或身体高度，那正是 2.0 抖动的原因，所以除非找到不影响外观的办法，否则不要动。
5. **预览读取 VRCFury 的换装状态**，这样有形态键联动的鞋会量得更准。
6. **VPM 仓库**，让 VCC 可以直接安装和更新。

如果客户端实测证明移动视角不可靠，最稳的替代方案是：每种鞋高各上传一个模型，每个模型都用主鞋的静态做法。代价是换鞋等于换模型。
