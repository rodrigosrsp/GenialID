# Genial Agent — Relatório de Status

**Data:** 2025-01-XX  
**Autor:** Equipe Desktop  
**Versão do Agent:** `winui-demo-1.0.0`  
**Stack:** WinUI 3 / .NET 8 / Windows App SDK 1.8  
**Servidor:** `https://187.127.0.48.nip.io`

---

## ✅ O QUE FUNCIONA

### 1. App Desktop (WinUI 3)
- ✅ Compila e roda como app desempacotado (sem MSIX)
- ✅ Instalador funcional (`deploy\install.cmd`)
- ✅ Tray icon com menu de contexto
- ✅ Minimiza para tray ao fechar (não encerra)
- ✅ Leitura de config de `C:\ProgramData\GenialAgent\config.toml`
- ✅ Geração e persistência de `agent_id` (GUID 32 chars hex)
- ✅ Detecção do RustDesk (`--get-id`) → Status "Pronto"

### 2. Autenticação Google OAuth
- ✅ `GET /auth/google/url` → Retorna JSON com `auth_url`
- ✅ Agent faz GET, extrai `auth_url`, abre no browser
- ✅ Listener HTTP local em `http://localhost:8765/`
- ✅ Callback recebido em `/callback` com `token`, `user_id`, `user`
- ✅ Fallback: extrai `user_id` do JWT se não vier na query string
- ✅ Validação via `GET /api/me` com Bearer token
- ✅ Persistência do token e user_id em disco
- ✅ Login testado com: `rodrigo.soares@genialcare.com.br`
- ✅ UserID capturado: `2e437a64-9871-442b-bb48-4d620e45c20b`

### 3. Comunicação com Servidor
- ✅ Auth header: `Authorization: Bearer genial-agent-secret`
- ✅ Timeout configurado: 15s
- ✅ Serialização JSON com `DefaultJsonTypeInfoResolver` (fix para Windows App SDK trimming)

---

## ❌ O QUE ESTÁ FALHANDO

### 1. Check-in retorna HTTP 500

**Endpoints afetados:**
- `POST /api/register` → **500 Internal Server Error**
- `POST /api/agent/checkin` → **500 Internal Server Error**

**Frequência:** 100% das tentativas (a cada 60s)

**Erro no Agent:**
```
Erro no check-in: Response status code does not indicate success: 500 (Internal Server Error).
```

**Observação:** O agent não consegue ver o body da resposta 500 porque usa `EnsureSuccessStatusCode()`. A causa real está nos logs do servidor.

---

## 📋 PAYLOADS ENVIADOS PELO AGENT

### POST /api/register

```json
{
  "agent_id": "c7242a53486f4f159ca9543852ca94d7",
  "hostname": "DESKTOP-ACER",
  "user": "Acer",
  "platform": "windows"
}
```

> **Nota:** `serial_number` é `null` e omitido do JSON (`JsonIgnoreCondition.WhenWritingNull`).

### POST /api/agent/checkin

```json
{
  "agent_id": "c7242a53486f4f159ca9543852ca94d7",
  "hostname": "DESKTOP-ACER",
  "os_name": "Windows",
  "os_version": "Microsoft Windows NT 10.0.22631.0",
  "os_arch": "x64",
  "cpu_cores": 8,
  "ram_total_mb": 7890,
  "ram_used_mb": 45,
  "disk_total_gb": 476,
  "disk_free_gb": 320,
  "ip_local": "192.168.1.100",
  "mac_address": "A4:B1:C1:D2:E3:F4",
  "domain": "DESKTOP-ACER",
  "logged_user": "Acer",
  "agent_version": "winui-demo-1.0.0",
  "platform": "windows",
  "software": [],
  "uptime_seconds": 123456
}
```

> **Campos omitidos (null):** `genial_id`, `cpu_model`, `cpu_usage_percent`, `ip_public`, `serial_number`, `manufacturer`, `model`, `logged_user_email`, `rustdesk_id` (se RustDesk não instalado)

### Headers em todas as requests:

```
Authorization: Bearer genial-agent-secret
Content-Type: application/json; charset=utf-8
```

---

## 🔍 DIAGNÓSTICO DO 500

### Hipóteses (ordem de probabilidade):

1. **Coluna faltando na tabela `devices`**  
   O checkin INSERT tem 27 campos. Se alguma migration não foi executada (ex: `software_json`, `uptime_seconds`, `genial_id`), o PostgreSQL retorna erro.

2. **Tipo de dado incompatível**  
   Ex: `ram_used_mb` é enviado como int pelo agent mas a coluna espera algo diferente.

3. **Constraint UNIQUE em `genial_id`**  
   Se `serverAssignGenialId()` falha ao gerar um ID único em 10 tentativas.

4. **Variável de ambiente `AGENT_SECRET` diferente**  
   Se o server usa um secret diferente de `genial-agent-secret`, o middleware `authenticateAgent` retornaria 401, não 500. Portanto, a autenticação está passando.

### Como diagnosticar no servidor:

```bash
# Ver logs do container da API
docker logs genial-api --tail 100 | grep -i "error\|checkin\|register"

# Testar o register manualmente
curl -X POST https://187.127.0.48.nip.io/api/register \
  -H "Authorization: Bearer genial-agent-secret" \
  -H "Content-Type: application/json" \
  -d '{"agent_id":"test-001","hostname":"TEST","user":"test","platform":"windows"}'

# Verificar colunas da tabela devices
docker exec -it genial-db psql -U postgres -d genialhub -c "\d devices"

# Verificar se migrations estão atualizadas
docker exec -it genial-db psql -U postgres -d genialhub \
  -c "SELECT * FROM schema_migrations ORDER BY id DESC LIMIT 5"
```

---

## 📁 ESTRUTURA DO AGENT

### Arquivos em `C:\ProgramData\GenialAgent\`

| Arquivo | Conteúdo | Criado por |
|---|---|---|
| `config.toml` | Configuração (URL, secret, auth) | Instalador |
| `agent-id.txt` | GUID 32 hex (identidade do device) | Agent (1ª execução) |
| `genial-id.txt` | 8 chars alfanumérico (atribuído pelo server) | Agent (após register) |
| `oauth-token.txt` | JWT do Google OAuth | Agent (após login) |
| `oauth-device-id.txt` | GUID do device para OAuth | Agent (1ª execução) |
| `user-id.txt` | UUID do user autenticado | Agent (após login) |

### Config atual (`config.toml`)

```toml
[server]
url = "https://187.127.0.48.nip.io"
agent_secret = "genial-agent-secret"

[agent]
checkin_interval = 60

[auth]
google_auth_url = "/auth/google/url"
local_oauth_prefix = "http://localhost:8765/"
desktop_callback_url = "http://localhost:8765/callback"
tenant_id = "default"
```

---

## 🔄 FLUXO DO AGENT

```
Início
  │
  ├─ Ler config.toml
  ├─ Gerar/carregar agent_id
  ├─ Carregar genial_id, oauth_token, user_id (se existem)
  │
  ├─ POST /api/register  ← { agent_id, hostname, user, platform }
  │   └─ Server retorna { device: { genial_id: "ABCD1234" } }
  │
  ├─ POST /api/agent/checkin  ← { agent_id, hardware, network, rustdesk... }
  │   └─ Server retorna { device: { genial_id } }
  │
  └─ Timer a cada 60s → repete register + checkin
  
Login Google (manual, botão):
  │
  ├─ GET /auth/google/url?device_id=...&tenant_id=...&redirect_uri=...
  │   └─ Server retorna { auth_url: "https://accounts.google.com/..." }
  │
  ├─ Abre auth_url no browser
  ├─ Listener em localhost:8765 aguarda callback
  │   └─ Callback: /callback?token=JWT&user_id=UUID&user=email
  │
  └─ GET /api/me (Bearer JWT) → valida sessão
```

---

## 📌 AÇÃO NECESSÁRIA DO SERVIDOR

1. **Verificar logs do erro 500** em `/api/register` e `/api/agent/checkin`
2. **Confirmar schema da tabela `devices`** — precisa ter todas as colunas do INSERT (27 campos)
3. **Executar migrations pendentes** se houver
4. **Retornar o body do erro 500** para podermos ajustar o payload se necessário

---

## 📌 PRÓXIMOS PASSOS (Agent)

- [ ] Capturar body da resposta 500 e exibir na Timeline
- [ ] Enviar `logged_user_email` após login Google
- [ ] Integrar `POST /api/agent/link-google` para vincular device ao user
- [ ] Melhorar detecção de `serial_number` (WMI)
- [ ] Melhorar detecção de `manufacturer` e `model` (WMI)
- [ ] Adicionar coleta de software instalado (`collect_software`)
