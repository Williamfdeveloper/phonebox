# Widgets CasaOS e Watch Winder: desenho

Status: aprovado em 2026-12-30. Revisto no mesmo dia: o autor aprovou criar uma API no firmware do ESP32.

## Objetivo

Usar um tablet Android antigo de 7" como painel fixo que mostra os dados de um servidor CasaOS e controla por completo
um watch winder de 4 motores (ESP32 + Arduino Uno). O repositório é público e o winder pode virar produto, então
nada da casa do autor fica no código.

## Fora desta versão

- Mudar o firmware do Uno, o site do winder ou os horários e ciclos do ESP32. O ESP32 só ganha a API v1.
- Ligar, parar ou instalar apps do CasaOS pelo tablet (só leitura).
- Factory Reset pelo tablet: apaga o Wi-Fi e toda a configuração. Continua só no site do winder.
- Controle fora da rede local, login no winder, nome e ícone próprios do app.

## Caminhos considerados

| Caminho | A favor | Contra |
|---|---|---|
| **Widgets nativos no fork (escolhido pelo autor)** | Integrado aos ajustes, à pareação e ao visual do PhoneBox | Exige gerar o próprio agente e o próprio APK, e acompanhar o projeto original |
| Página própria aberta pelo PhoneBox | Não altera o PhoneBox | Mais um serviço para instalar; visual separado |
| MQTT no firmware | Usa widgets prontos | Mexe num firmware que já funciona e exige um broker |

## Como as partes se ligam

```
Tablet (app) <-- conexão pareada --> Agente PhoneBox --HTTP--> ESP32 --serial--> Uno --> motores
                                            └--------HTTP--> CasaOS
```

- O tablet fala só com o agente. Ele nunca recebe endereços, usuário ou senha.
- O ESP32 decide horários, ciclos e velocidades. O Uno só executa. O winder continua sozinho se o tablet ou o
  agente cair.
- O agente deve rodar no servidor Linux do CasaOS, pelo pacote de Linux do PhoneBox e por Wi-Fi, para o painel não
  depender do PC. **A testar** no servidor real; a alternativa é rodar no PC, com o painel parado quando ele desligar.

## Widget Watch Winder

### Tela

```
┌ WINDER ── online ── 14:32 ─ soneca 22:00–07:00 ┐
│ M1 ativo     M2 ativo    M3 ativo    M4 off    │
│ normal       lento       normal      —         │
│ gira 3 min   gira 5 min  gira 3 min            │
│ espera 10    espera 15   espera 10             │
│ [▶][■][⌂]    [▶][■][⌂]   [▶][■][⌂]   [▶][■][⌂] │
│ [Rodar todos] [Parar todos] [Home] [Ajustes]   │
└────────────────────────────────────────────────┘
```

- Tocar num motor abre os ajustes dele: ativo, passos por volta (mínimo 200), velocidade (5 níveis), tempo de giro
  (mínimo 1 min) e tempo de espera (mínimo 0).
- **Ajustes:** início e fim da soneca, fuso, copiar o Motor 1 para todos, sincronizar hora e log do Uno.
- Mudanças só valem ao tocar em **Salvar**. Uma atualização automática nunca apaga o que está sendo editado.
- Em tamanho pequeno, o widget mostra o resumo e os botões gerais; os motores rolam na horizontal.

### API do ESP32

O winder ganha a API v1 (`/api/v1/`, descrita em `docs/API.md` do projeto QuadWatchWinder). Rodar, parar e home não mudam
a configuração, e o ESP32 informa o estado de cada motor e o tempo até o próximo giro. O site continua com as rotas antigas.

### Regras

0. Toda chamada leva a chave de API do winder (`X-Api-Key`). O winder sorteia a chave e a mostra na página dele; a pessoa a
   cola nos ajustes do PhoneBox. O PhoneBox a guarda como segredo: nem o tablet nem a página de ajustes a recebem de volta, e
   ela só é enviada ao endereço para o qual foi salva.
1. O agente usa só a API v1. Um winder com firmware antigo responde 404, e o widget pede para atualizar o firmware.
2. Salvar leva a `revision` lida. Se alguém mudou a configuração depois da leitura, o winder recusa e o widget avisa.
3. O agente consulta o winder no máximo a cada 3 s, só com o widget em uma página ativa, uma requisição por vez.
4. Um comando sem resposta não é repetido sozinho; o widget avisa que não sabe se foi executado.
5. Estado desconhecido aparece como "sem informação", nunca como um palpite.
6. Rodar durante a soneca é recusado. O widget avisa isso antes do toque.
7. O tablet envia só o id do winder, a ação e valores que o agente confere. Nunca um endereço ou uma rota.
8. A opção **Permitir controle** do widget vem desligada, como nos outros widgets que controlam algo. O agente a
   confere a cada comando.

## Widget CasaOS

- **Resumo:** uso e temperatura da CPU, memória, disco e rede. **Apps:** nome e se está rodando ou parado, com os
  parados primeiro. A opção **Mostrar** escolhe a visão.
- Dados: `POST /v1/users/login`, `GET /v1/sys/utilization` e a lista de apps em `/v2/app_management/compose`.
- O token vence em 3 h. O agente o renova com `/v1/users/refresh` e só refaz o login se a renovação falhar. O CasaOS
  limita as tentativas de login, então uma senha errada para as tentativas até os ajustes mudarem.
- Leitura a cada 5 s para o resumo e 30 s para os apps, só com o widget na tela.
- Um dado que o servidor não informa (a temperatura, por exemplo) fica oculto, nunca vira zero.
- **A testar** no servidor real: o formato do disco na resposta e a versão do CasaOS.

## Ajustes no computador

- **Watch winder:** nome, endereço e botão **Testar**. Aceita `winder.local`, mas o recomendado é um IP reservado no
  roteador.
- **CasaOS:** nome, endereço, porta, usuário, senha e botão **Testar**.
- Os dois vêm desligados. A senha fica só na configuração do agente, não volta para a tela e não vai para o log.

## Organização do código

- Arquivos próprios para cada integração: configuração e leitor no agente, widget no painel, textos e testes.
- Nos arquivos comuns do PhoneBox entram só os registros necessários (catálogo, rotas permitidas, configuração,
  ajustes), para facilitar trazer as novidades do projeto original.
- Código e comentários em inglês, como pede o PhoneBox. Textos nas 25 línguas do projeto, com português revisado.
- A licença MIT e o aviso de copyright originais são mantidos. Senhas, IPs e chave de assinatura nunca entram no
  repositório.

## Tablet

O painel abre com WebView 80 ou mais novo e ajusta bem os tamanhos a partir do 105. Os widgets novos precisam ser
usáveis em 1024×600 e no WebView 80. Android e WebView do tablet ainda não foram conferidos.

## Como saber que ficou pronto

- As regras da API passam em testes no PC, e o firmware compila.
- Um ESP32 simulado, com a API v1, prova que cada ação vai para a rota certa, uma única vez, e que cada recusa vira o
  aviso certo.
- Um CasaOS simulado cobre token vencido, senha errada e campos ausentes.
- Testes confirmam que o tablet não recebe endereço nem senha, e que sem **Permitir controle** nada é enviado.
- Os testes existentes do PhoneBox continuam passando.
- No aparelho real, com o autor: cada botão e cada ajuste, conferidos também no site do winder.

## Ordem de construção

1. Widget Winder com ESP32 simulado, depois no aparelho real.
2. Widget CasaOS.
3. APK, instalação no tablet e agente no servidor.

O APK precisa do JDK 17 e do Android SDK 36, que não estão instalados no PC de desenvolvimento.

## Fica anotado para o produto

- A API pede a chave, mas o site do winder continua sem senha e mostra a chave a quem está na mesma rede. Pôr senha no
  site é um passo necessário antes de vender: qualquer pessoa na mesma rede controla o winder e pode fazer o Factory Reset.
- "Muito lento" usa 1500 µs por passo e "lento" usa 3000 µs, então "muito lento" gira mais rápido.
- Soneca com início igual ao fim: o ESP32 entende "pode rodar sempre" e o Uno, "só nesse minuto". A API recusa; o site aceita.
- `RESET_CONFIG_ON_NEW_UPLOAD` está `true` no código atual. Conferir se atualizar o firmware deve mesmo apagar a
  configuração do cliente.
