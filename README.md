# 鞋底高度同步（ShoeHeightSync）

VRChat 模型换鞋时，自动调整站立高度，让每双鞋的鞋底都刚好踩在地面上，视角跟着一起升高。

*A non-destructive Unity tool for VRChat avatars: when you switch shoes in game, the whole avatar stands higher or lower so that every sole touches the ground, and the viewpoint follows. The editor supports English, Simplified Chinese and Japanese.*

![插件窗口（旧版示意）](docs/images/window.png)

**Tools → ShoeHeightSync** · 右上角切换语言 / Select a language in the upper right / 右上で言語を選択。

- 自动检测每双鞋的鞋底低于地面多少毫米
- 上传前预览每套衣服调整前后的对比：脚部、全身、视角
- 菜单开关用 Modular Avatar 制作，可以放到任意子菜单，只占 1 bit 同步参数
- 非破坏性：场景里的模型不改动，所有调整只在上传时的副本里生成
- 支持 Modular Avatar、VRCFury 和手写动画的换装开关
- 加了新衣服，点「扫描鞋子」更新列表。自动扫描跳过袜类，识别不到的网格可手动添加

> **验证范围**：编辑器中的几何预览和动画测试不能模拟 VRChat 的 IK。请按[客户端检查清单](docs/tutorial.md#5-进游戏检查)验证视角、全身追踪和远端表现。

## 安装

需要 Unity 2022.3、VRChat SDK Avatars 3.7 以上、[Modular Avatar](https://modular-avatar.nadena.dev/docs/intro) 1.17 以上。测试时用的是 SDK 3.10.4 和 Modular Avatar 1.18.1。

1. 在 VCC 或 ALCOM 里给模型项目安装 Modular Avatar。
2. 从 [Releases](../../releases/latest) 下载 `ShoeHeightSync-x.y.z.unitypackage`。
3. 拖进 Unity 的 Project 窗口，点 Import。

## 快速开始

1. 打开菜单 **Tools → ShoeHeightSync**，把场景里的模型拖进去。
2. 点「检测鞋子并添加到模型」。
3. 确认「主鞋」是你最常穿的那双，点鞋子旁的「预览」或底部的「全部预览」查看对比图。
4. 正常上传。

详细步骤和常见问题见 **[使用教程](docs/tutorial.md)**。

## 三种模式的效果

| | 主鞋（最常穿的那双） | 其他鞋 |
|---|---|---|
| 桌面、半身 | 上传时定好高度和视角球 | 将鞋高差叠加到当前姿势，稳定后尝试更新本地视角 |
| 全身追踪 | 同上 | 用小幅缩放补足，高度差 17 mm 时约 1.5% |

全身追踪的差别来自 VRChat：游戏里唯一能移动视角的功能，据玩家反馈[在全身追踪下不生效](https://feedback.vrchat.com/bug-reports/p/1010-temporary-pose-space-does-not-actviate-when-in-fullbody)。

## 二次开发

从 **[docs/development.md](docs/development.md)** 开始，里面有代码地图、不能破坏的规则、测试方法和待办。

用 AI Agent 开发时，可以让它先读这份指南，也可以不读，由你决定。[AGENTS.md](AGENTS.md) 会让 Agent 先告诉你这件事。

| 文档 | 内容 |
|---|---|
| [docs/tutorial.md](docs/tutorial.md) | 使用教程、进游戏检查清单、常见问题 |
| [docs/development.md](docs/development.md) | 开发指南：环境、结构、规则、测试、发布、待办 |
| [docs/decisions.md](docs/decisions.md) | 为什么这样做：试过什么、否定了什么、踩过的坑 |
| [CHANGELOG.md](CHANGELOG.md) | 更新记录 |

仓库自带一个用代码生成的方块人偶，不需要任何模型就能跑测试。

## 许可

[MIT](LICENSE)，可以自由使用、修改和再发布。

依赖 [Modular Avatar 和 NDMF](https://github.com/bdunderscore)。使用临时姿势空间的思路，参考了 VRChat 社区的移动类工具（如 ChangeLocomotion），没有使用它们的代码或素材。本项目与 VRChat 官方无关。
