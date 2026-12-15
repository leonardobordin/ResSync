# ResSync

Copyright (c) 2026 Leonardo Silva Bordin

> **Projeto desenvolvido inteiramente por Inteligência Artificial (GitHub Copilot / Claude).**

**ResSync** é uma aplicação Windows (WPF) que gerencia automaticamente resolução de tela, taxa de atualização e, em GPUs NVIDIA, Digital Vibrance/saturação ao detectar que jogos ou aplicativos específicos foram iniciados.

![ResSync Screenshot](docs/screenshot.png)

---

## Funcionalidades

- **Monitoramento de Processos** — Detecta automaticamente quando jogos/apps são executados com base no nome do processo.
- **Ajuste Automático de Display** — Altera resolução e taxa de atualização quando o app monitorado inicia.
- **Restauração Automática** — Reverte todas as configurações de display quando o app monitorado é encerrado.
- **Suporte Multi-Monitor** — Permite direcionar perfis para qualquer monitor conectado. Os monitores são identificados pela configuração de display do Windows (nome EDID + saída física), então a escolha sobrevive a renumeração de `DISPLAYn`, troca de portas e monitores idênticos.
- **Plano de Energia** — Cada perfil pode ativar um plano de energia ao abrir o jogo e outro ao fechar (ou voltar ao plano que estava ativo antes).
- **Integração NVIDIA** — Controla Digital Vibrance e Saturação Extra via NvAPI (`nvapi64.dll`), com escolha do monitor afetado: o mesmo da resolução, um monitor específico ou todos.
- **Suporte AMD/Outras GPUs** — Mantém somente as opções de resolução, sem exibir controles NVIDIA.
- **System Tray** — Minimiza para a bandeja do sistema com menu de contexto.
- **Início com Windows** — Pode iniciar automaticamente com o Windows e já minimizado na bandeja.
- **Instalador e atualizador** — `ResSync-Setup.exe` instala o ResSync e também o atualiza. A cada commit na `main` o GitHub Actions gera uma nova release com o instalador; o ResSync verifica as Releases ao abrir (ou manualmente nas configurações), baixa o instalador, confere o checksum e atualiza sozinho.
- **Perfis Persistentes** — Configurações salvas em JSON em `%AppData%\ResSync\config.json`.

---

## Tecnologias

| Componente           | Tecnologia                                         |
| -------------------- | -------------------------------------------------- |
| Framework            | .NET 9.0 (WPF + Windows Forms para NotifyIcon)     |
| Linguagem            | C# 13                                              |
| Display              | Win32 P/Invoke (`ChangeDisplaySettingsEx`)              |
| Vibrance (NVIDIA)    | NvAPI (`nvapi64.dll`)                               |
| Configuração         | `System.Text.Json`                                  |
| Arquitetura          | MVVM (Model-View-ViewModel)                         |

---

## Estrutura do Projeto

```
ResSync.slnx                      # Arquivo de solução
README.md                         # Documentação do projeto
LICENSE                           # Apache License 2.0
NOTICE                            # Créditos e aviso de atribuição
docs/
└── screenshot.png                # Captura de tela da aplicação
installer/
├── ResSync.iss                   # Script do instalador/atualizador (Inno Setup)
└── build-installer.ps1           # Publica o app e gera ResSync-Setup.exe
ResolutionManager/                # Projeto principal (WPF)
├── App.xaml / App.xaml.cs        # Ponto de entrada, system tray, ciclo de vida
├── GlobalUsings.cs               # Aliases globais (WPF vs WinForms)
├── AssemblyInfo.cs               # Informações do assembly
├── Models/
│   ├── AppConfiguration.cs       # Configuração geral da aplicação
│   ├── AppProfile.cs             # Perfil por aplicativo (resolução, vibrance, monitor)
│   ├── DisplayMonitor.cs         # Representação de um monitor físico (ID estável + ID legado)
│   ├── DisplayResolution.cs      # Resolução + taxa de atualização
│   ├── PowerPlan.cs              # Plano de energia do Windows
│   ├── VibranceTargetOption.cs   # Opção do seletor "monitor do Digital Vibrance"
│   └── UpdateInfo.cs             # Resultado da verificação de atualização
├── Native/
│   └── NativeMethods.cs          # P/Invoke: display settings, gamma ramp, teclado
├── Helpers/
│   ├── Converters.cs             # Value converters WPF (Null→Visibility, Bool→Brush…)
│   └── RelayCommand.cs           # Implementação de ICommand
├── Services/
│   ├── AppLogger.cs             # Log simples em %AppData%\ResSync\
│   ├── IDisplayService.cs        # Interface — resolução, vibrance, saturação
│   ├── DisplayService.cs         # Implementação via Win32 + NvAPI
│   ├── IProcessMonitorService.cs
│   ├── ProcessMonitorService.cs  # Polling de processos (intervalo de 1s)
│   ├── IConfigurationService.cs
│   ├── ConfigurationService.cs   # Persistência JSON em %AppData%\ResSync\
│   ├── IPowerPlanService.cs
│   ├── PowerPlanService.cs       # Planos de energia via powrprof.dll
│   ├── GitHubUpdateService.cs    # Busca releases, baixa e executa o instalador
│   └── NvApiService.cs           # Wrapper NvAPI (Digital Vibrance NVIDIA, alvo estrito por monitor)
├── ViewModels/
│   ├── BaseViewModel.cs          # INotifyPropertyChanged base
│   ├── MainViewModel.cs          # ViewModel principal
│   └── ProfileViewModel.cs       # ViewModel de perfil para binding
└── Views/
    ├── MainWindow.xaml            # UI principal (custom chrome, dark theme)
    └── MainWindow.xaml.cs         # Code-behind da janela principal
```

---

## Instalação e Atualização

1. Baixe **`ResSync-Setup.exe`** na [última release](https://github.com/leonardobordin/ResSync/releases/latest) e execute.
2. A instalação é por usuário (não pede administrador) e cria atalho no Menu Iniciar. Seus perfis ficam em `%AppData%\ResSync` e são mantidos nas atualizações.
3. Para **atualizar**, execute o `ResSync-Setup.exe` mais recente por cima da instalação — ou deixe o próprio ResSync fazer isso quando avisar que há uma versão nova. O instalador fecha o ResSync, troca os arquivos e abre a versão nova.

Cada release também traz um ZIP portátil (extraia e execute `ResSync.exe`).

---

## Pré-requisitos

- **Windows 10/11**
- **.NET 9.0 SDK** — [Download](https://dotnet.microsoft.com/download/dotnet/9.0)
- GPU NVIDIA opcional para Digital Vibrance e Saturação Extra. Em AMD/outras GPUs, o app exibe apenas resolução.

---

## Como Compilar

```bash
# Build
dotnet build ResolutionManager/ResolutionManager.csproj

# Publicar self-contained para Windows x64
dotnet publish ResolutionManager/ResolutionManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish

# Gerar o instalador (publica + compila com Inno Setup 6.3+) em artifacts/ResSync-Setup.exe
./installer/build-installer.ps1
```

---

## Como Usar

1. Execute **ResSync**.
2. Crie um novo perfil clicando em **+**.
3. Selecione o executável do jogo/aplicativo.
4. Escolha o monitor de destino, a resolução de entrada e a resolução ao fechar.
5. Opcionalmente escolha o **Plano de Energia ao Abrir** e o **Plano de Energia ao Fechar** (em "Restaurar o plano anterior" o ResSync volta ao plano que estava ativo antes do jogo).
6. Em GPUs NVIDIA, configure também Digital Vibrance/Saturação Extra e escolha em qual **monitor** eles valem (o mesmo da resolução, um específico ou todos).
7. Use **Aplicar** ou o submenu de aplicação para testar imediatamente, ou ative o monitoramento para aplicar tudo automaticamente quando o app abrir.
8. Em **Configurações**, ajuste a verificação automática de atualizações ou use **Buscar Atualização** manualmente.
9. Minimize para a bandeja do sistema para manter o ResSync rodando em segundo plano.

---

## Licença

ResSync é um projeto open source licenciado sob a **Apache License 2.0**.

Este projeto foi criado por **Leonardo Silva Bordin**. Ao redistribuir, modificar
ou publicar versões derivadas, mantenha os arquivos `LICENSE` e `NOTICE` e preserve
os avisos de copyright e atribuição do autor original.
