# MAGI ShiftOptimizer（Windows 版）

看護師・スタッフの勤務表を自動で組む Windows 11 用アプリ（C#/.NET 8 + WinUI 3）。
Android 版（[`ichirocc/magi7ichiro-fork`](https://github.com/ichirocc/magi7ichiro-fork)、Kotlin）の移植で、ルール・採点・組み方は Android 版と同じです。

- **使う**: [Releases](https://github.com/ichirocc/-MAGI_PC/releases) から setup.exe を入れます。手順と注意は [`windows/README.md`](./windows/README.md)
- **直す・調べる**: まず [`windows/README.md`](./windows/README.md)（構成・ビルドとテスト・変更の記録）、作業の決まりは [`CLAUDE.md`](./CLAUDE.md)
- **残っている作業**: [Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86) と [Issue の一覧](https://github.com/ichirocc/-MAGI_PC/issues)

## フォルダ

| 場所 | 中身 |
|---|---|
| `windows/` | Windows 版のアプリ・計算・テスト・インストーラー |
| `docs/` | 業務ルールと設計の文書。Android 版からの写し |
| `app/`・`tools/native/` | Android 版の写し。C++ との照合の検査（`native-parity.yml`）だけが使う |

## 文書の目次

| ファイル | 何が書いてあるか |
|---|---|
| [`windows/README.md`](./windows/README.md) | Windows 版の構成・入れ方・変更の記録（**最初に読む**） |
| [`windows/installer/README.md`](./windows/installer/README.md) | インストーラーの作り方と署名 |
| [`docs/business-logic.md`](./docs/business-logic.md) | 違反の数え方・重み（**業務ルールの正解**） |
| [`docs/data-models.md`](./docs/data-models.md) | データの項目名と型（**無い項目を作らない**） |
| [`docs/sudo_model.md`](./docs/sudo_model.md) | 全体像の図 |
| [`docs/algorithm_portfolio.md`](./docs/algorithm_portfolio.md) | 探索と仕上げの台帳 |
| [`docs/lessons.md`](./docs/lessons.md) | 教訓 |
| [`docs/overview.md`](./docs/overview.md)・[`requirements.md`](./docs/requirements.md)・[`design.md`](./docs/design.md)・[`architecture.md`](./docs/architecture.md)・[`screen_spec.md`](./docs/screen_spec.md)・[`magi_design_system.md`](./docs/magi_design_system.md)・[`v6_engine_native_port.md`](./docs/v6_engine_native_port.md) | 移植のころの Android 版の説明。今の形は Android 版のリポジトリが正 |
| [`docs/archive/`](./docs/archive/) | 移植時点の Android 版の README と CLAUDE.md の写し |
