# Watch Winder Widget Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Um widget do PhoneBox que mostra e controla por completo um watch winder de 4 motores com ESP32, sem mudar o firmware.

**Architecture:** O agente lê e comanda o ESP32 por HTTP (`WinderMonitor`), com uma fila por aparelho. O tablet recebe só nome, configuração e estado, e envia id, ação e valores que o agente valida. O modelo a seguir em tudo é a integração **Lights** (`LightsConfig.cs`, `LightsMonitor.cs`, `widgets/lights.js`, `LightsTests.cs`).

**Tech Stack:** .NET 10, xUnit, JavaScript sem framework, Playwright.

**Spec:** `docs/superpowers/specs/2026-12-30-casaos-winder-widgets-design.md` (parte do Winder; o CasaOS terá plano próprio)

## Global Constraints

- Os firmwares do ESP32 e do Uno não mudam. `/factory_reset` nunca é chamado nem citado no código do agente ou do painel.
- `save_config`, `motor_action` e `run_all` levam sempre a configuração completa dos 4 motores, a soneca e o fuso, lidos de `/get_config` logo antes. Leitura falhou: nada é enviado.
- Um comando nunca é reenviado sozinho.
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
5. O log do Uno tem linhas vazias, cortadas ou antigas depois de reiniciar: "sem informação", nunca um estado inventado (Tarefa 2).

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

### Task 2: Leitura e escrita do protocolo do ESP32

**Files:**
- Create: `agent/PhoneBox.Agent/WinderProtocol.cs`
- Test: `agent/PhoneBox.Agent.Tests/WinderTests.cs`

**Interfaces:**
- Produces:
  - `record WinderMotor(bool Enabled, int Steps, string Speed, int RunMinutes, int WaitMinutes)`
  - `record WinderSettings(string SleepStart, string SleepEnd, int TzOffset, IReadOnlyList<WinderMotor> Motors)` com `string Revision` (hash dos valores)
  - `static class WinderProtocol`: `WinderSettings ParseSettings(string json)` (lança `JsonException`), `string? ParseTime(string json)` (`"HH:mm"`), `IReadOnlyList<string> ParseLog(string json)`, `IReadOnlyList<KeyValuePair<string,string>> Form(WinderSettings s)`, `IReadOnlyList<string> MotorStates(IReadOnlyList<string> log)`, `bool Asleep(WinderSettings s, string? time)`, `bool Valid(WinderSettings next, WinderSettings current)`

- [ ] **Step 1: Escrever os testes.** `Config` é este JSON, no formato exato do firmware:

```csharp
private const string Config = """{"sleepStart":"22:00","sleepEnd":"07:00","tzOffset":-3,"m1":{"enabled":true,"stepsPerRev":3200,"speedValue":750,"speedLabel":"normal","runMinutes":3,"waitMinutes":10},"m2":{"enabled":true,"stepsPerRev":3200,"speedValue":3000,"speedLabel":"lento","runMinutes":5,"waitMinutes":15},"m3":{"enabled":true,"stepsPerRev":3200,"speedValue":375,"speedLabel":"rapido","runMinutes":3,"waitMinutes":0},"m4":{"enabled":false,"stepsPerRev":3200,"speedValue":750,"speedLabel":"normal","runMinutes":3,"waitMinutes":0}}""";

[Fact] public void TheFormCarriesEveryMotorAndLeavesOutOnlyADisabledOnesSwitch()
{
    var f = WinderProtocol.Form(WinderProtocol.ParseSettings(Config)).ToDictionary(p => p.Key, p => p.Value);
    Assert.Equal(("22:00", "07:00", "-3"), (f["sleepStart"], f["sleepEnd"], f["tzOffset"]));
    Assert.Equal(("on", "3200", "lento", "5", "15"), (f["m2_enabled"], f["m2_steps"], f["m2_speed"], f["m2_time"], f["m2_wait"]));
    Assert.False(f.ContainsKey("m4_enabled")); // the firmware reads the field's presence, not its value
    Assert.Equal("3200", f["m4_steps"]);
}
[Theory] [InlineData("<html>router</html>")] [InlineData("{}")] [InlineData("[]")] [InlineData("""{"sleepStart":"22:00","sleepEnd":"07:00","tzOffset":-3,"m1":{}}""")]
public void AnotherDevicesAnswerIsNotAWinder(string body) => Assert.ThrowsAny<JsonException>(() => WinderProtocol.ParseSettings(body));

[Fact] public void MotorStatesComeFromTheLastLineOfEachMotor()
{
    Assert.Equal(["running", "stopped", "asleep", "disabled"], WinderProtocol.MotorStates(["M2 RUN D=750 T=3", "M1 RUN D=750 T=3", "M2 STOP", "M3 TIME OFF", "M4 CFG OFF", "M1 HALF", "NOW OK"]));
    Assert.Equal(["homing", "unknown", "unknown", "unknown"], WinderProtocol.MotorStates(["", "M1 HOME", "M2 RU", "M9 STOP"]));
    Assert.Equal(["stopped", "stopped", "stopped", "stopped"], WinderProtocol.MotorStates(["M1 RUN D=750 T=3", "DRV OFF"]));
    Assert.All(WinderProtocol.MotorStates(["M1 RUN D=750 T=3", "WATCH WINDER UNO READY"]), s => Assert.Equal("unknown", s));
}
[Theory] [InlineData("23:30", true)] [InlineData("06:59", true)] [InlineData("07:00", false)] [InlineData("22:00", false)] [InlineData(null, false)]
public void SleepFollowsTheUnosWindow(string? time, bool asleep) => Assert.Equal(asleep, WinderProtocol.Asleep(WinderProtocol.ParseSettings(Config), time));
```

  E `ValidRefusesWhatTheFirmwareWouldChangeSilently`: recusa passos 199 e 100001, giro 0 e 241, espera -1 e 1441, velocidade `turbo`, hora `7:00` e `24:00`, fuso -13 e 15, e 3 motores; aceita um valor fora da faixa que já esteja em `current` e não mudou.

- [ ] **Step 2: Rodar e ver falhar.** `dotnet test agent/PhoneBox.Agent.Tests --filter WinderTests`
- [ ] **Step 3: Implementar.** Estados: `RUN`/`HALF`/`REV`/`ENDWAIT` = `running`; `HOME` = `homing`; `STOP` = `stopped`; `TIME OFF` = `asleep`; `CFG OFF` = `disabled`; `DRV OFF` = todos `stopped` até ali; `WATCH WINDER UNO READY` = todos `unknown`; só linhas completas contam. Pode rodar de `sleepEnd` a `sleepStart`, com as duas pontas incluídas, como no Uno. Velocidades: `muito_lento`, `lento`, `normal`, `rapido`, `muito_rapido`. Faixas: passos 200–100000, giro 1–240, espera 0–1440, fuso -12–14.
- [ ] **Step 4: Rodar e ver passar.**
- [ ] **Step 5: Commit** `Agent: read and write the watch winder's settings`

### Task 3: Leitor e comandos

**Files:**
- Create: `agent/PhoneBox.Agent/WinderMonitor.cs`
- Modify: `agent/PhoneBox.Agent/widgets.json` (entrada `winder` após `lights`), `Program.cs` (`AddMonitor<WinderMonitor>` e rotas), `Lan.cs`
- Test: `agent/PhoneBox.Agent.Tests/WinderTests.cs`

**Interfaces:**
- Consumes: Tarefas 1 e 2; `PanelWidgets.Find`, `PanelWidgets.OnPagesOf`, `ValueRateGate`, `KlipperMonitor.NewClient`.
- Produces:
  - `WinderMonitor : BackgroundService`, `const string WidgetType = "winder"`, `Refusal(int Status, string Code, string Error)`
  - `record WinderStatus(string Id, string Name, string State, string? ErrorKind, string? Time, bool Asleep, string? Revision, WinderSettings? Settings, IReadOnlyList<string> Motors, IReadOnlyList<string>? Log)`
  - `IReadOnlyList<WinderStatus> Snapshot(string? deviceId)`
  - `Task<Refusal?> Act(string? deviceId, string? widget, string id, string action, int? motor, ValueRateGate gate, CancellationToken ct)`; ações `run`, `stop`, `home` (com `motor` 1–4 ou sem, para todos) e `sync`
  - `Task<Refusal?> Save(string? deviceId, string? widget, string id, WinderSave body, ValueRateGate gate, CancellationToken ct)`; `record WinderSave(string Revision, WinderSettings Settings, bool CopyFirst)`
  - `Task<WinderTestResult> Test(WinderDevice typed, CancellationToken ct)`; `record WinderTestResult(bool Ok, string? ErrorKind)`
  - Rotas: `GET /api/winder` → `{ enabled, winders }`; `POST /api/winder/action/{id}?widget&action&motor`; `POST /api/winder/save/{id}?widget` (corpo `WinderSave`); `POST /api/winder/test` (só local)
  - Opções do widget: `winder` (texto, nome; vazio = todos), `control` (bool, `false`), `log` (bool, `false`). Tamanho `w:8 h:4 minW:3 minH:2`.

- [ ] **Step 1: Escrever a fixture e os testes.** `Fixture : HttpMessageHandler` como em `LightsTests`, imitando o firmware: guarda a configuração e, em `/save_config`, `/motor_action` e `/run_all`, aplica as regras de `readFormToCfg` (motor sem `mN_enabled` fica desativado; `save_config` sem fuso grava 0). Testes e o que afirmam:

| Teste | Afirma |
|---|---|
| `RunningOneMotorChangesNoOther` | após `Act(run, 1)`, a configuração simulada é idêntica à inicial; o último POST é `/motor_action` com `motor=1&action=run` |
| `RunAllAndSaveKeepTheTimeZone` | fuso continua -3 depois dos dois |
| `NothingIsSentWhenTheSettingsCannotBeRead` | `/get_config` com 500 ou HTML → código `offline` ou `notWinder`, zero POST |
| `AnAnswerThatNeverComesIsNotSentAgain` | POST que expira → código `unknown`, exatamente 1 POST |
| `ASaveOverNewerSettingsIsRefused` | revisão antiga → 409 `changed`, zero POST |
| `CopyFirstUsesTheFirmwaresOwnAction` | POST `/save_config` contém `action=applyGlobal` |
| `WithoutControlNothingIsSent` | `control=false`, widget ausente, página desativada ou winder de outro nome → 403, zero requisição |
| `BadActionsAndMotorsAreRefused` | `factory_reset`, `run` com motor 0 ou 5, `sync` com motor → 400 |
| `TheFifthCommandInASecondIsRefused` | 429 |
| `OnlyAShownWinderIsAskedAndOneAtATime` | sem widget não há GET; em paralelo, no máximo 1 requisição simultânea |
| `ThePhoneNeverGetsTheAddress` | JSON de `Snapshot` e de `ToPublic()` sem o host; `Log` nulo se a opção `log` está desligada |

  `OnlyTheWidgetsPathsAreOpenToThePhone` (em `WinderTests.cs`, com `Lan.AllowedOverLan`, como em `LightsTests`): `/api/winder`, `/api/winder/action/x` e `/api/winder/save/x` permitidas; `/api/winder/test` recusada.

- [ ] **Step 2: Rodar e ver falhar.** `dotnet test agent/PhoneBox.Agent.Tests --filter WinderTests`
- [ ] **Step 3: Implementar** no molde de `LightsMonitor` (um `Slot` com `SemaphoreSlim` por aparelho, permissão conferida de novo com `GetLive()` antes do envio). Pontos que diferem:
  - `ConnectionClose = true` em toda requisição: o `HttpClient` pode repetir um POST quando uma conexão reaproveitada caiu.
  - Ler e enviar ocorrem dentro da mesma vez na fila.
  - Falha antes do POST = `offline`/`notWinder` (502). Falha depois de iniciar o POST = `unknown` (504).
  - `run` sem motor usa `/run_all`; `stop` e `home` sem motor usam `/stop_all` e `/home_all`, sem formulário; `sync` usa `/sync_now`.
  - Leitura: `/get_config`, `/time` e `/uno_log` em sequência, a cada 3 s. Com erro, a espera dobra até 30 s.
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
| ajustes de um motor | Salvar envia `revision` e os 4 motores; só o editado muda |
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
- [ ] **Step 4: Testar com o autor, no ESP32 real e no painel do navegador.** Anotar a configuração em `/get_config` antes. Conferir cada botão e cada ajuste também no site do winder. Ao fim, `/get_config` deve ser igual ao anotado.
- [ ] **Step 5: Tablet.** Conferir Android e WebView. Com o ok do autor para o `push`, ativar o Actions no fork, rodar o workflow `build` à mão na branch `winder-widget` (o push de uma branch não o dispara) e baixar o `phonebox-apk`; assim não é preciso instalar JDK e Android SDK. É um APK de teste: a versão para clientes terá chave de assinatura própria.
