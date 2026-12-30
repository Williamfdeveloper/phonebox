# Watch Winder Widget Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Um widget do PhoneBox que mostra e controla por completo um watch winder de 4 motores com ESP32, pela API v1 do firmware.

**Architecture:** O agente lê e comanda o ESP32 por HTTP (`WinderMonitor`), com uma fila por aparelho. O tablet recebe só nome, configuração e estado, e envia id, ação e valores que o agente valida. O modelo a seguir em tudo é a integração **Lights** (`LightsConfig.cs`, `LightsMonitor.cs`, `widgets/lights.js`, `LightsTests.cs`).

**Tech Stack:** .NET 10, xUnit, JavaScript sem framework, Playwright.

**Spec:** `docs/superpowers/specs/2026-12-30-casaos-winder-widgets-design.md` (parte do Winder; o CasaOS terá plano próprio)

## Global Constraints

- O agente usa só `/api/v1/` (contrato em `docs/API.md` do QuadWatchWinder, branch `api-v1`). `/factory_reset` nunca é chamado nem citado.
- Um comando nunca é reenviado sozinho.
- `WinderDevice.ApiKey` é segredo, no molde do Klipper (`Redact`, `KeepApiKeys`, `ForTest`): a página de ajustes recebe só `apiKeySet`; o tablet, nada. Chave recusada = `key`.
- O tablet nunca recebe endereço ou porta. `control` vem desligado e é conferido pelo agente a cada comando.
- O ESP32 é consultado no máximo a cada 3 s, só com o widget numa página ativa, uma requisição por vez.
- Código, comentários e commits em inglês. Textos nas 25 línguas do projeto.
- Painel compatível com Chromium 80 (sem `inset`, `||=`, métodos privados) e usável em 1024×600.
- Nenhum IP, senha ou nome real no repositório. Exemplos usam `192.168.1.90`.

## Review Focus

1. A configuração muda no site do winder enquanto alguém a edita no tablet: salvar é recusado com aviso, sem sobrescrever (Tarefa 3).
2. O ESP32 aceita o comando, mas a resposta se perde: o widget diz que não sabe se foi executado, sem repetir (Tarefa 3).
3. O IP passa a ser de outro aparelho, que responde HTML ou JSON alheio: erro claro e nenhum comando (Tarefas 2 e 3).
4. Toques repetidos em Rodar: no máximo um comando em andamento por winder no painel, com limite no agente (Tarefas 3 e 5).
5. O winder ainda tem o firmware antigo, sem a API: o widget pede para atualizar, em vez de parecer fora do ar (Tarefa 3).

---

### Task 1: Configuração do winder no agente

**Files:**
- Create: `agent/PhoneBox.Agent/WinderConfig.cs`
- Modify: `agent/PhoneBox.Agent/Config.cs` (propriedade e `Normalized`, ao lado de `Lights`), `config.default.json`, `config.default.linux.json`, `config.default.macos.json`
- Test: `agent/PhoneBox.Agent.Tests/WinderTests.cs`

**Interfaces:**
- Produces: `WinderDevice { string? Id; string? Name; string? Host; int Port = 80 }`; `WinderConfig { const int MaxDevices = 4; bool Enabled; List<WinderDevice> Devices; internal static WinderConfig Normalized(WinderConfig?); internal static WinderDevice? Usable(WinderDevice) }`; `AgentConfig.Winder` (JSON `winder`).

- [ ] **Step 1: Criar a branch.** `git switch -c winder-widget`
- [ ] **Step 2: Escrever os testes**

```csharp
[Fact] public void AWinderIsOffByDefaultAndKeepsOnlyLocalAddresses()
{
    Assert.False(new WinderConfig().Enabled);
    var c = WinderConfig.Normalized(new() { Devices = [
        new() { Name = "Desk", Host = "192.168.1.90" }, new() { Name = "Net", Host = "8.8.8.8" },
        new() { Name = "Desk", Host = "winder.local", Port = 99999 } ] });
    Assert.Equal(["Desk", "Desk 2"], c.Devices.Select(d => d.Name));
    Assert.All(c.Devices, d => Assert.Equal(80, d.Port));
    Assert.Equal(2, c.Devices.Select(d => d.Id).Distinct().Count());
}
[Fact] public void AtMostFourWindersAreKept() =>
    Assert.Equal(4, WinderConfig.Normalized(new() { Devices = [.. Enumerable.Range(1, 6).Select(i => new WinderDevice { Host = $"192.168.1.{i}" })] }).Devices.Count);
```

- [ ] **Step 3: Rodar e ver falhar.** `dotnet test agent/PhoneBox.Agent.Tests --filter WinderTests` → erro de compilação, `WinderConfig` não existe.
- [ ] **Step 4: Implementar** conforme as assinaturas. Regras de id, nome repetido e endereço local iguais às de `LightsConfig`. Nome vazio vira `Winder`. Nos três JSON: `"winder": { "enabled": false, "devices": [] }`, com comentário.
- [ ] **Step 5: Rodar e ver passar** (mesmo comando).
- [ ] **Step 6: Commit** `Agent: watch winder settings`

### Task 2: Contrato da API v1 no agente

**Files:**
- Create: `agent/PhoneBox.Agent/WinderProtocol.cs`
- Test: `agent/PhoneBox.Agent.Tests/WinderTests.cs`

**Interfaces:**
- Produces:
  - `record WinderMotor(bool Enabled, int Steps, string Speed, int RunMinutes, int WaitMinutes, string State, int? NextRunSec)`
  - `record WinderReport(string? Time, int TzOffset, string SleepStart, string SleepEnd, bool Asleep, bool Resetting, string Revision, IReadOnlyList<WinderMotor> Motors)`
  - `record WinderMotorChange(bool? Enabled, int? Steps, string? Speed, int? RunMinutes, int? WaitMinutes)`
  - `record WinderChange(string? Revision, string? SleepStart, string? SleepEnd, int? TzOffset, IReadOnlyList<WinderMotorChange?>? Motors, bool CopyFirst)`
  - `static class WinderProtocol`: `WinderReport Parse(string json)` (lança `JsonException`), `IReadOnlyList<string> ParseLog(string json)`, `IReadOnlyList<KeyValuePair<string,string>>? Form(WinderChange c)` (nulo se um valor for inválido ou nada mudar)

- [ ] **Step 1: Testes.** `Parse` lê o exemplo de `docs/API.md` com 4 motores; recusa HTML, `{}`, `api` diferente de 1, 3 motores e tipos errados; um `state` novo vira `unknown`. `Form` envia só os campos presentes, com os nomes da API; recusa os limites de `docs/API.md`, soneca com início igual ao fim, 5 motores e revisão ausente ou fora de `^[0-9a-f]{1,8}$`.
- [ ] **Step 2: Rodar e ver falhar.** `dotnet test agent/PhoneBox.Agent.Tests -f net10.0 --filter WinderTests`
- [ ] **Step 3: Implementar.**
- [ ] **Step 4: Rodar e ver passar.**
- [ ] **Step 5: Commit** `Agent: the watch winder's API`

### Task 3: Leitor e comandos

**Files:**
- Create: `agent/PhoneBox.Agent/WinderMonitor.cs`
- Modify: `agent/PhoneBox.Agent/widgets.json` (entrada `winder` após `lights`), `Program.cs` (`AddMonitor<WinderMonitor>` e rotas), `Lan.cs`
- Test: `agent/PhoneBox.Agent.Tests/WinderTests.cs`

**Interfaces:**
- Consumes: Tarefas 1 e 2; `PanelWidgets.Find`, `PanelWidgets.OnPagesOf`, `ValueRateGate`, `KlipperMonitor.NewClient`.
- Produces:
  - `WinderMonitor : BackgroundService`, `const string WidgetType = "winder"`, `Refusal(int Status, string Code, string Error)`
  - `record WinderStatus(string Id, string Name, string State, string? ErrorKind, WinderReport? Report, IReadOnlyList<string>? Log)`
  - `IReadOnlyList<WinderStatus> Snapshot(string? deviceId)`
  - `Task<Refusal?> Act(string? deviceId, string? widget, string id, string action, int? motor, ValueRateGate gate, CancellationToken ct)`; ações `run`, `stop`, `home` (com `motor` 1–4 ou sem, para todos) e `sync`
  - `Task<Refusal?> Save(string? deviceId, string? widget, string id, WinderChange body, ValueRateGate gate, CancellationToken ct)`
  - `Task<WinderTestResult> Test(WinderDevice typed, CancellationToken ct)`; `record WinderTestResult(bool Ok, string? ErrorKind)`
  - Rotas: `GET /api/winder` → `{ enabled, winders }`; `POST /api/winder/action/{id}?widget&action&motor`; `POST /api/winder/save/{id}?widget` (corpo `WinderChange`); `POST /api/winder/test` (só local)
  - Opções do widget: `winder` (texto, nome; vazio = todos), `control` (bool, `false`), `log` (bool, `false`). Tamanho `w:8 h:4 minW:3 minH:2`.

- [ ] **Step 1: Escrever a fixture e os testes.** `Fixture : HttpMessageHandler` como em `LightsTests`, imitando a API v1. Testes e o que afirmam:

| Teste | Afirma |
|---|---|
| `EachActionGoesToItsOwnPathOnce` | `run`/`stop`/`home` com e sem motor e `sync` → um POST na rota de `docs/API.md`, sem corpo |
| `AWindersRefusalReachesThePhoneAsItsCode` | 409 `asleep`, `disabled`, `changed`, `resetting`; 400 `value`; 503 `noTime` → o mesmo código |
| `AnOldFirmwareIsSaidToBeOne` | 404 → `ErrorKind` `oldFirmware` |
| `AnAnswerThatNeverComesIsNotSentAgain` | POST que expira → código `unknown`, exatamente 1 POST |
| `ASaveSendsOnlyWhatChanged` | corpo só com `revision` e os campos alterados; a resposta atualiza o `Snapshot` |
| `WithoutControlNothingIsSent` | `control=false`, widget ausente, página desativada ou winder de outro nome → 403, zero requisição |
| `BadActionsAndMotorsAreRefused` | `factory_reset`, `run` com motor 0 ou 5, `sync` com motor → 400 |
| `TheFifthCommandInASecondIsRefused` | 429 |
| `OnlyAShownWinderIsAskedAndOneAtATime` | sem widget não há GET; em paralelo, no máximo 1 requisição simultânea |
| `ThePhoneNeverGetsTheAddress` | JSON de `Snapshot` e de `ToPublic()` sem o host; `Log` nulo se a opção `log` está desligada |

  `OnlyTheWidgetsPathsAreOpenToThePhone` (em `WinderTests.cs`, com `Lan.AllowedOverLan`, como em `LightsTests`): `/api/winder`, `/api/winder/action/x` e `/api/winder/save/x` permitidas; `/api/winder/test` recusada.

- [ ] **Step 2: Rodar e ver falhar.** `dotnet test agent/PhoneBox.Agent.Tests --filter WinderTests`
- [ ] **Step 3: Implementar** no molde de `LightsMonitor` (um `Slot` com `SemaphoreSlim` por aparelho, permissão conferida de novo com `GetLive()` antes do envio). Pontos que diferem:
  - `ConnectionClose = true` em toda requisição: o `HttpClient` pode repetir um POST quando uma conexão reaproveitada caiu.
  - Conexão recusada ou nome não encontrado = `offline` (502), pois nada foi enviado. Outra falha do POST = `unknown` (504).
  - Leitura: `/api/v1/status` e, se algum widget mostra o log, `/api/v1/log`, a cada 3 s. Com erro, a espera dobra até 30 s.
- [ ] **Step 4: Rodar e ver passar.** Depois `dotnet test agent/PhoneBox.Agent.Tests` inteiro, sem falhas novas.
- [ ] **Step 5: Commit** `Agent: watch winder reader and controls`

### Task 4: Ajustes no computador

**Files:**
- Create: `android/app/src/main/assets/www/locale-zz-winder.js`
- Modify: `agent/PhoneBox.Agent/settings.html` (cartão `winderCard` após `lightsCard`, `data-area="connections"`, `data-status="winder.enabled"`; todos os pontos onde `lights.elgato` é tratado), `index.html` (lista `TEXTS`), `tools/pages/demo.js` (configuração)
- Test: `tools/ui-tests/winder-settings.spec.js`

**Interfaces:**
- Consumes: `cfg.winder.devices`, `POST /api/winder/test`.
- Produces: textos `s.winder.*` e `w.winder.*`, usados na Tarefa 5.

- [ ] **Step 1: Escrever os testes Playwright:** adicionar um winder preenche nome, endereço e porta 80 e entra no salvamento; o botão Adicionar desativa com 4; **Testar** mostra sucesso e cada erro (`network`, `notLocal`, `notWinder`); o cartão aparece no índice como Desligado.
- [ ] **Step 2: Rodar e ver falhar.** `cd tools/ui-tests && npx playwright test winder-settings`
- [ ] **Step 3: Implementar** com o cartão de luzes como modelo. A dica explica: reservar um IP no roteador, `winder.local` pode não funcionar e o ESP32 não tem senha, então use só em rede confiável.
- [ ] **Step 4: Rodar e ver passar**, junto com `npx playwright test i18n settings`.
- [ ] **Step 5: Commit** `Settings: watch winder card`

### Task 5: Widget no painel

**Files:**
- Create: `android/app/src/main/assets/www/widgets/winder.js`
- Modify: `main.js` (import e `WIDGET_ICONS`: `winder: '⌚'`), `style.css` (prefixo `.wd-`), `locale-zz-winder.js`, `tools/pages/demo.js` (respostas de `/api/winder*`), `README.md` (172 → 173 widgets)
- Test: `tools/ui-tests/winder-widget.spec.js`

**Interfaces:**
- Consumes: rotas da Tarefa 3; `api`, `toast`, `every` como em `widgets/lights.js`.
- Produces: `W.winder`.

- [ ] **Step 1: Escrever os testes Playwright**

| Teste | Afirma |
|---|---|
| mostra os quatro motores | nome, online, hora, soneca `22:00–07:00`, velocidade, giro, espera e estado de cada um |
| sem `control` não há botões | nenhum `button` de ação ou ajuste no widget |
| rodar um motor | um POST `action?…action=run&motor=1`; botões daquele winder travados até a resposta |
| ajustes de um motor | Salvar envia `revision` e só o que mudou |
| ajustes gerais | soneca, fuso, copiar Motor 1 (pede confirmação), sincronizar hora e log se ligado |
| edição não é perdida | uma atualização durante a edição mantém o valor digitado |
| respostas | `changed`, `unknown`, `offline` e `429` mostram cada um o seu aviso |
| soneca | com `asleep`, Rodar mostra o aviso antes do toque |
| estado `unknown` | mostra "sem informação" |
| 1024×600 e widget 3×2 | sem corte; botões com no mínimo 40 px; no pequeno, resumo e botões gerais |

- [ ] **Step 2: Rodar e ver falhar.** `npx playwright test winder-widget`
- [ ] **Step 3: Implementar.** Texto sempre por `textContent`. Os ajustes abrem dentro do próprio widget e a atualização automática não redesenha o formulário aberto.
- [ ] **Step 4: Rodar e ver passar**, junto com `npx playwright test legacy-css syntax-level i18n` e `python tools/check-release.py`.
- [ ] **Step 5: Commit** `Panel: watch winder widget`

### Task 6: Documentação e prova no aparelho real

**Files:**
- Create: `docs/WINDER.md` (o que faz, ajustes, rotas do ESP32 usadas, segurança)
- Modify: `docs/GUIDE.md` (linha em Web & data), `PRIVACY.md` (conexão local com o winder)

- [ ] **Step 1: Escrever a documentação** em inglês, sem dados reais.
- [ ] **Step 2: Rodar tudo.** `dotnet test agent/PhoneBox.Agent.Tests`, `npx playwright test`, `python tools/check-release.py` → sem falhas novas em relação à `main`.
- [ ] **Step 3: Commit** `Docs: watch winder`
- [ ] **Step 4: Testar com o autor, no ESP32 real e no painel do navegador.** Gravar antes o firmware da branch `api-v1`, sem mudar a `FW_VERSION`. Anotar `/api/v1/status`. Conferir cada botão e cada ajuste também no site do winder. Ao fim, a configuração deve ser igual ao anotado.
- [ ] **Step 5: Tablet.** Conferir Android e WebView. Com o ok do autor para o `push`, ativar o Actions no fork, rodar o workflow `build` à mão na branch `winder-widget` (o push de uma branch não o dispara) e baixar o `phonebox-apk`; assim não é preciso instalar JDK e Android SDK. É um APK de teste: a versão para clientes terá chave de assinatura própria.
