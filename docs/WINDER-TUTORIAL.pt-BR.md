# Instalar o PhoneBox e controlar o Watch Winder pelo tablet

Os mesmos passos do vídeo, com os comandos prontos para copiar. O tablet fala com o PC, e o PC fala com o winder: o PC precisa ficar
ligado, e os três na mesma rede.

**Você precisa de:** winder ligado, com a versão nova do programa no ESP32 e no Arduino; PC com Windows 10 ou 11; tablet com Android 5
ou mais novo; cabo USB que transmita dados.

## 1. Pegar a chave do winder

1. No navegador do PC, abra `http://winder.local`.
2. Em **Conectar ao PhoneBox**, clique em **Copiar chave**. Ela funciona como uma senha: não mostre a ninguém.

## 2. Preparar o tablet

1. Em **Configurações › Sobre**, toque 7 vezes em **Número da versão**.
2. Volte, abra **Opções do desenvolvedor** (às vezes em **Sistema › Avançado**) e ligue a **Depuração USB**.
3. Na Play Store, atualize o **Google Chrome**. O painel precisa da versão 80 ou mais nova.
4. Conecte o tablet ao PC pelo cabo.

## 3. Instalar no PC e no tablet

A versão oficial do PhoneBox **não tem** o widget do winder. Use a desta página.

1. Abra o PowerShell (não como administrador) e instale os programas necessários:

   ```powershell
   winget install Git.Git Microsoft.DotNet.SDK.10 Google.PlatformTools Google.AndroidStudio
   ```

2. Abra o **Android Studio** uma vez, escolha a instalação **Standard**, aceite as licenças e espere terminar. Feche-o e abra um
   PowerShell **novo**.
3. Baixe o projeto:

   ```powershell
   git clone -b winder-widget https://github.com/Williamfdeveloper/phonebox
   cd phonebox
   ```

4. Com o cabo conectado, rode o comando abaixo. No tablet, marque **Sempre permitir** e toque em **Permitir**.

   ```powershell
   adb devices
   ```

   Rode de novo: ao lado do tablet deve aparecer `device`, e não `unauthorized`.
5. Instale no PC e no tablet:

   ```powershell
   $env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr"
   $env:ANDROID_HOME = "$env:LOCALAPPDATA\Android\Sdk"
   powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -Apk -Autostart
   ```

   No fim aparecem `PhoneBox is running` e `Success`, e o PhoneBox abre no tablet.

## 4. Confiar no tablet

1. No navegador do PC, abra `http://127.0.0.1:8765`.
2. No aviso sobre o tablet, clique em **Revisar** e depois em **Confiar**. No topo aparece **Telefone conectado**.

## 5. Ligar o Wi-Fi

1. No menu, em **Sistema**, clique em **Wi-Fi & Tailscale**.
2. Ligue **Permitir conexão sem cabo USB**, clique em **Salvar** e em **Reiniciar para aplicar**.
3. Se o Windows perguntar sobre o firewall, permita na rede da sua casa.
4. Espere o tablet conectar pelo cabo mais uma vez. Depois, pode tirar o cabo.

## 6. Conectar o winder

1. No menu, em **Conexões**, clique em **Winders de relógio** e em **＋ Adicionar um winder**.
2. Deixe o endereço `winder.local`, cole a chave e clique em **Testar**. Deve aparecer **Watch winder encontrado**.
3. Ligue **Ler os watch winders** e clique em **Salvar**.

Com vários winders em grupo, adicione só um: os outros vêm junto.

## 7. Colocar o winder na tela

1. No menu, clique em **Páginas**, em **Nova página** e em **Página em branco**.
2. Em **Adicionar um widget**, procure por `winder` e clique no resultado.
3. Marque **Permitir controlar o winder pelo celular**. Sem isso, os botões não aparecem.
4. Para aumentar o widget, arraste o canto dele. Clique em **Salvar**.

## 8. Usar

- **Triângulo, quadrado e casinha:** girar, parar e ir para a posição inicial. Os do alto valem para todos os motores.
- **Tocar no motor:** velocidade, minutos de giro e de espera, passos por volta.
- **Em execução até…:** horário de soneca, porta e procura dos motores.
- **Lápis:** nome do winder.

## Para não parar de funcionar

- Não aceite a atualização para uma versão oficial mais nova, no PC nem no tablet: ela não tem o widget do winder.
- Deixe o PC ligado e o tablet no carregador.
- Desligue a **Depuração USB** quando terminar.

## Se der erro

| O que aparece | O que fazer |
| --- | --- |
| **PC não conectado** | Abra o **PhoneBox** no menu Iniciar do PC. Confira se o tablet está na mesma rede. |
| **Tela escura com aviso de WebView antigo** | Atualize o Google Chrome na Play Store. |
| **Não foi possível acessar o winder** | Veja se `winder.local` abre no navegador do PC. Redes de convidados costumam bloquear esse nome: nesse caso, use o IP do winder. |
| **O winder não aceita a chave** | Copie a chave de novo na página do winder. |
| **O programa deste winder ainda não tem a API** | Grave a versão nova no ESP32 e no Arduino. |
| `No authorised Android device found` | Aceite o aviso no tablet e rode o instalador de novo. |
