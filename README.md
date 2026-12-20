# cu-android-ci

把《Casualties: Unknown》PC v1.0.2 反导出的 Unity 工程重新编译为 Android APK 的构建仓库。

## 组成

- `ci/AndroidBuilder.cs` —— 构建入口（Mono 后端 / ARM64 / minSdk 24），由 game-ci 通过 `-executeMethod AndroidBuilder.Build` 调用。
- `.github/workflows/probe.yml` —— 连通性自检：确认 runner 能拉到工程分卷和 Unity 镜像。
- `.github/workflows/build.yml` —— 正式构建：下载分卷 → 解包 → 注入构建脚本 → Unity 构建 → 上传 APK。

## 需要的 Secrets

| 名称 | 说明 |
|---|---|
| `UNITY_EMAIL` | Unity 账号邮箱（Personal 免费账号即可） |
| `UNITY_PASSWORD` | Unity 账号密码 |
| `UNITY_LICENSE` | 可选，`.ulf` 许可证文件内容（用邮箱密码激活时可留空） |

## 工程素材

工程本体（约 450MB）不进仓库，构建时从外部下载五卷合并解包。
