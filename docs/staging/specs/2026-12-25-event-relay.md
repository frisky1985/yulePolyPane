# PolyPane 事件中转设计稿（最小可用版）

日期：2026-12-25　基线：v2.3.0（`92e54a4`）
状态：最小版随 v2.4.0 交付；v2.5.0 补齐加密载荷解密与常驻部署
来源：`docs/ROADMAP.md` M3“实时事件由中转服务承担”。M3.1–M3.3 的连接器都是**拉取式**同步，只能等下一次手动/定时同步；本稿补上“外部系统主动推一条，我们收下来”的最小闭环。
本稿覆盖：本地 HTTP 接收入口、飞书与 GitLab 的验签与去重、飞书加密载荷解密、待同步事件文件、常驻部署方式、桌面端的消费方式与边界。

## 1. 目标与边界

目标：让飞书/GitLab 的 webhook 有一个合法的落点，不丢事件、不重复处理，并把“有新事件”变成界面上可见的提示。

明确不做（本版）：

- 不做守护进程的自动安装器、不做开机自启的跨平台统一方案（只提供 systemd 单元与手工步骤）；
- 不做 TLS 与公网暴露；
- 不改连接器的拉取逻辑：事件只是**触发提示**，真正的数据仍由现有同步流程从 API 拉取；
- 不做权限、多项目路由与限流。

## 2. 结构

| 组件 | 位置 | 职责 |
| --- | --- | --- |
| `RelayRequest` / `RelayResponse` | `src/PolyPane.Core/Traceability/Relay/RelayEndpoint.cs` | 与 socket 无关的请求/响应模型，让规则可单测 |
| `RelayEndpoint` | 同上 | 路由、验签、载荷规范化、写箱 |
| `RelayInbox` | `src/PolyPane.Core/Traceability/Relay/RelayInbox.cs` | `.polypane/trace/relay-events.json` 的读写、去重、清理 |
| `PolyPane.Relay` | `src/PolyPane.Relay/` | `HttpListener` 宿主，把 HTTP 转成 `RelayRequest` |

关键设计：**把 HTTP 与协议规则分开**。`RelayEndpoint.HandleAsync` 只吃 `RelayRequest`，因此验签、去重、健康检查全部可以在没有网络、没有端口的单元测试里覆盖；`Program.cs` 仅负责监听与转发。

## 3. 协议

| 路由 | 方法 | 行为 |
| --- | --- | --- |
| `/health` | GET | `{"status":"ok","pending":N}`，`N` 为待同步事件总数 |
| `/feishu/events` | POST | 验签 → 加密载荷解密（需配置 encrypt key）→ `url_verification` 回 challenge → 入箱 |
| `/gitlab/events` | POST | 校验 `X-Gitlab-Token` → 入箱 |
| 其他 | * | 405（非 GET/POST）或 404（未知路径） |

飞书签名：`SHA256(timestamp + nonce + encryptKey + body)` 的小写十六进制，头为 `X-Lark-Signature`、`X-Lark-Request-Timestamp`、`X-Lark-Request-Nonce`；比较用 `CryptographicOperations.FixedTimeEquals`。**配置了 encrypt key 就强制验签**，未配置时跳过（仅用于本地试跑）。

飞书加密载荷：`{"encrypt":"<base64>"}` 用 AES-256-CBC 封装，密钥是 encrypt key 的 SHA256，载荷前 16 字节是 IV，其余是 PKCS7 填充的密文（`FeishuPayloadCipher`）。**签名覆盖的是加密后的原文**，所以顺序固定为“先验签、再解密”。解密后的事件与明文事件走同一条分支：`url_verification` 在解密后也能正确回 challenge；解密失败返回 400 且不落盘；未配置 encrypt key 时返回 202 并明确提示缺少配置。

事件身份与去重：

- 飞书：`header.event_id` 直接作 Id；
- GitLab：`{X-Gitlab-Event}:{object_kind}:{checkout_sha | object_attributes.id | iid | created_at}`；
- 重复投递返回 `202 {"status":"duplicate"}`，不重复写盘——webhook 的重试是常态，去重必须由接收端负责。

`RelayInbox` 上限 200 条，超出丢最旧的；写入走临时文件 + `File.Move` 原子替换；`SemaphoreSlim` 串行化并发写。文件是派生数据，删掉只丢历史。

## 4. 桌面端消费

- 飞书/GitLab 卡片摘要末尾追加 ` · N relay event(s)`（按来源分别计数），提示“有外部变更待拉取”；
- 该来源同步**成功**后清空该来源的事件（`RelayInbox.ClearAsync(root, source)`），失败则保留，避免把没拉到的变更当已消费；
- 不新增后台轮询：计数在每次刷新摘要时读取文件。

## 5. 运行方式

```bash
export POLYPANE_RELAY_ROOT=/path/to/project
export POLYPANE_RELAY_PORT=5280
export POLYPANE_FEISHU_ENCRYPT_KEY=...        # 可选，设置后强制验签
export POLYPANE_GITLAB_WEBHOOK_TOKEN=...      # 可选，设置后强制校验
dotnet run --project src/PolyPane.Relay
```

在飞书开放平台/GitLab 项目里把 webhook 指向 `http://<本机>:5280/feishu/events` 或 `/gitlab/events`。仅监听 `localhost`，需要外部可达时由使用者自行用隧道（如 `ssh -R`）暴露，本服务不负责。

### 常驻部署（systemd 用户单元）

`deploy/polypane-relay.service` 是可直接使用的单元模板：

```bash
# 1. 发布中转程序到固定路径
dotnet publish src/PolyPane.Relay -c Release -o /opt/polypane

# 2. 安装并启用（用户级，不需要 root）
mkdir -p ~/.config/systemd/user
cp deploy/polypane-relay.service ~/.config/systemd/user/
systemctl --user daemon-reload
systemctl --user enable --now polypane-relay

# 3. 检查
systemctl --user status polypane-relay
curl http://localhost:5280/health
journalctl --user -u polypane-relay -f
```

凭据放在 `~/.config/polypane/relay.env`（`POLYPANE_FEISHU_ENCRYPT_KEY=...`、`POLYPANE_GITLAB_WEBHOOK_TOKEN=...`）并由单元里的 `EnvironmentFile` 引入，不要写字面量进单元文件；需要登录前就启动时执行 `loginctl enable-linger $USER`。

## 6. 验收

| 项 | 判据 |
| --- | --- |
| 签名 | 公式与文档一致；错签/缺签返回 401；未配置 key 时不拦截 |
| 回调握手 | `url_verification` 原样回 challenge，且不落盘 |
| 去重 | 同一飞书 `event_id`、同一 GitLab `checkout_sha` 第二次投递返回 `duplicate` |
| 加密载荷 | 配置 encrypt key 时解密后照常入箱，`url_verification` 在解密后仍回 challenge；错误密钥或非 base64 返回 400 且不落盘；未配置 key 时返回 202 并提示缺少配置 |
| 健康检查 | `pending` 等于箱内事件数；未知路径 404 |
| 计数 | 可按来源分别计数，`Clear` 只清指定来源 |
| 回归 | `dotnet test PolyPane.slnx -c Release` 全绿，`dotnet build` 0 警告 |

验证结果：394 个用例全绿（中转相关 13 个，含 4 个加解密用例），构建 0 警告。

## 7. 边界与风险

- 只监听 `localhost` 的明文 HTTP；公网使用必须自己加隧道与 TLS。
- 未配置 `POLYPANE_FEISHU_ENCRYPT_KEY` 时，加密投递只得到 202，不会进箱——要么配上密钥，要么在飞书后台关掉加密。
- 事件不携带业务语义，只是“该同步了”的信号；卡片不会因为事件而改变状态，仍需用户或定时任务触发同步。
- 去重依赖发送方提供稳定 Id；GitLab 若既无 `checkout_sha` 也无 `object_attributes`，会退化为随机 Id（即无法去重）。
- 没有认证的 `/health` 会暴露待同步事件数，仅限本机。
