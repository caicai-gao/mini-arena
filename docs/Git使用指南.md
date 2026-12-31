# Git / GitHub 使用指南（针对本项目）

> 写给第一次用 Git 管理自己项目的人。所有命令都可以直接复制执行。

---

## 0. 先搞清楚一件事：git 装在哪

你这台电脑的 git 是便携版（免安装），在这里：

```
C:\Users\你的用户名\Tools\MinGit\cmd\git.exe
```

**建议把它加进 PATH，以后就能直接敲 `git`**。在 PowerShell 里执行一次（只影响当前用户，可逆）：

```powershell
[Environment]::SetEnvironmentVariable(
  'Path',
  [Environment]::GetEnvironmentVariable('Path','User') + ';C:\Users\你的用户名\Tools\MinGit\cmd',
  'User')
```

执行后**关掉再重开终端**才生效。之后 `git --version` 能出版本号就成了。

如果暂时不想改 PATH，就把下面所有 `git` 换成完整路径：

```powershell
& 'C:\Users\你的用户名\Tools\MinGit\cmd\git.exe' status
```

---

## 1. 三个区域，理解这个就够了

```
 你编辑的文件        暂存区            本地仓库          远程仓库
 （工作区）   add→   (staging)  commit→  (.git)   push→  (GitHub)
```

- **工作区**：你在 Unity / IDEA 里改的文件
- **暂存区**：你挑出来"这次要提交的改动"
- **本地仓库**：提交后的历史，断网也能提交
- **远程仓库**：GitHub 上那份，push 才同步

关键认知：**commit 是本地动作，不联网**。你现在已经有一个提交了，哪怕 GitHub 连不上，历史也在。

---

## 2. 日常五步（90% 的用法）

```powershell
cd 'G:\Unity\游戏项目\My project'

git status                  # 我改了什么？
git diff                    # 具体改了哪几行？
git add -A                  # 全部加入暂存区（或 git add Assets/Scripts/xxx.cs 只加一个）
git commit -m "fix: 修正结算时战场仍在移动的问题"
git push                    # 同步到 GitHub
```

**commit message 写什么**（阅览者会看提交记录，这是隐性加分项）：

| 前缀 | 用途 | 例子 |
| --- | --- | --- |
| `feat:` | 新功能 | `feat: 新增第三处占点回血 Buff` |
| `fix:` | 修 bug | `fix: 结算后 Bot 仍在攻击` |
| `refactor:` | 重构 | `refactor: 拆分 Room 与 Session 管理` |
| `docs:` | 文档 | `docs: 补充联机操作步骤` |
| `chore:` | 杂项 | `chore: 忽略 Library 缓存目录` |

---

## 3. 看历史、看差异、回退

```powershell
git log --oneline --graph        # 提交历史（一行一条，带分支图）
git log -p Assets/Scripts/Net/NetClient.cs   # 某个文件的历史改动
git show b7abb37                 # 看某次提交改了什么

git diff                         # 工作区 vs 暂存区
git diff --staged                # 暂存区 vs 上次提交
```

**回退（按危险程度递增）**：

```powershell
git restore Assets/Scripts/X.cs          # 丢弃某个文件未暂存的修改（危险，改动没了）
git restore --staged Assets/Scripts/X.cs # 只把它移出暂存区，改动还在
git reset --soft HEAD~1                  # 撤销最后一次提交，改动保留在暂存区
git reset --hard HEAD~1                  # 撤销提交并丢弃改动（最危险，别乱用）
```

> 记住一条：**只要 commit 过，几乎都能救回来**；没 commit 就被 `--hard` 冲掉的，救不回来。

---

## 4. 分支（改大功能时用）

```powershell
git switch -c feature/room-list     # 建并切到新分支
# …改代码、commit…
git switch main                     # 切回主线
git merge feature/room-list         # 合并进来
git branch -d feature/room-list     # 删掉用完的分支
```

单人项目也可以一直用 `main`，分支不是必须的。但**评审时"我用分支管理功能开发"是个加分点**，值得练一两次。

---

## 5. 连上 GitHub（网络通了之后）

### 5.1 建远程仓库

在 GitHub 网页右上角 **+ → New repository**：

- Repository name：`mini-arena`
- 选 **Private**（先私有，评审时再改成 Public；公开了代码就被人看光了）
- **不要**勾 "Add a README file"（你本地已经有了，勾了会冲突）

建完后页面会给一个地址，形如：
`https://github.com/你的用户名/mini-arena.git`

### 5.2 关联并推送

```powershell
cd 'G:\Unity\游戏项目\My project'
git remote add origin https://github.com/你的用户名/mini-arena.git
git push -u origin main
```

**第一次 push 会弹出浏览器让你登录 GitHub**，点 Authorize 授权即可（git 自带凭证管理器，会记住，以后不用再登）。

如果没弹窗、卡在命令行要账号密码：密码**不能**填 GitHub 登录密码，要填 Personal Access Token（GitHub → Settings → Developer settings → Personal access tokens → Generate new token，勾 `repo` 权限）。

### 5.3 以后的日常

```powershell
git add -A
git commit -m "feat: xxx"
git push
```

就这三行。

---

## 6. 这个项目必须遵守的两条规矩

**① 永远不要提交 `Library/`、`Build/`、`Temp/`、`obj/`**

`Library` 已经 2GB、`Build` 72MB，都是可再生成的产物。已经写进 `.gitignore` 了，你不用管，但**别手动 `git add -f` 强行加**。

想确认某个文件是否被忽略：

```powershell
git check-ignore -v Library/
```

**② 不要把密钥、密码提交上去**

如果以后写了配置文件带账号密码，先在 `.gitignore` 里排除，再提交。

---

## 7. 评审时怎么用这个仓库加分

1. **提交历史要像样**：别一次 "init" 就完事。把功能拆成多次提交（`feat: 新增四职业配置`、`fix: 修正背刺倍伤判定`），阅览者点开 commit 列表能看出你的开发过程。
2. **README 是第一印象**：现在这份 README.md 有截图、技术栈、架构说明、已知限制——技术面看仓库 30 秒就能判断你懂不懂自己做的东西。
3. **写"已知限制"不是减分**：承认"没做预测回滚、没压测 4 人"，比吹得天花乱坠更可信，而且会给阅览者一个追问的入口，你能接住就是加分。
4. **Release 放 exe**：GitHub 仓库页右侧 **Releases → Draft a new release**，把 `MiniArena.exe` 打包成 zip 传上去，阅览者可以直接下载试玩——这比任何描述都有说服力。

---

## 8. 常见问题

| 现象 | 原因 / 解决 |
| --- | --- |
| `fatal: not a git repository` | 没在项目目录里，先 `cd 'G:\Unity\游戏项目\My project'` |
| `git` 不是内部或外部命令 | PATH 没配好，见第 0 节 |
| push 报 `Authentication failed` | 密码位置要填 Token，不是登录密码 |
| push 报 `Connection was reset` / 超时 | GitHub 网络不通，见第 9 节 |
| 误提交了 Library | `git rm -r --cached Library` 然后重新 commit（文件本身不删） |
| 中文文件名显示成 `\344\270\255` | 执行 `git config --global core.quotepath false`（已配好） |

---

## 9. 本机 GitHub 访问现状（已打通，2026-12-31 验证）

仓库已上线：**https://github.com/caicai-gao/mini-arena**

这台电脑 **`github.com` 仍被 DNS 解析到 `127.0.0.1`**，靠加速器接管本地端口才能出网。所以：

- 只要加速器开着，`git push` / `git pull` 正常；
- 加速器关掉，git 会报"连接被拒绝"，网页也打不开——这不是仓库坏了。

已经做过的三处配置（**别删，删了就得重配**）：

| 配置 | 值 | 作用 |
| --- | --- | --- |
| `http.sslBackend` | `openssl` | 加速器会做 TLS 中间人，Windows 自带的 schannel 后端会报 `CRYPT_E_NO_REVOCATION_CHECK`，换成 openssl |
| `http.sslCAInfo` | `C:/Users/你的用户名/Tools/git-ca-bundle.pem` | 把系统里 245 张根证书导出合并成 PEM，让 git 能验证加速器的证书（不是关掉校验） |
| 凭据 | Windows 凭据管理器里的 `git:https://github.com` | 用户名 `caicai-gao` + 个人访问令牌，已存好，`push` 不用再输密码 |

**注意**：浏览器 OAuth 那条路（`git-credential-manager` 弹"Connect to GitHub"）在本机会卡在换 token 那一步不动——已验证踩过坑。遇到再弹这个窗口，直接关掉，改走第 5.2 节说的 Personal Access Token 方式。

### 日常只要这三条

```powershell
cd 'G:\Unity\游戏项目\My project'
git add -A
git commit -m "feat: 说明这次改了什么"
git push
```

### 网络真出不去时的两条保底路

- **换 Gitee**：`https://gitee.com` 国内直连，命令一样，只把 `origin` 地址换成 gitee 的。
- **等网络恢复再推**：提交已经在本地了，网络一通 `git push` 就上去了，不会丢。
