# Auditoria Arquitetural e Plano de Migração — Beyound Larp (Sucessor do LL)

> **Status: Aprovado para Fase 0.** Decisões formalizadas pelo usuário em 2026-12-24:
> - **Stack:** **Tauri v2** (`Rust` + `TypeScript` / `Svelte 5` + `Vite`) — Opção A aprovada.
> - **Nome e pasta no repositório:** **Beyound Larp**, diretório `beyound-larp/` (slug sem espaços para compatibilidade com Cargo, Tauri e pipelines CI em Linux/Windows).
> - **Escopo do MVP (Fase 1):** Aprovado — priorizar Catálogo V2 + Isolamento com Save Vault + Delegação para Launcher Nativo + UI padrão VODKA antes dos checks avançados da Fase 2.

---

## 1. Diagnóstico

### 1.1 Auditoria do LL Atual (`E:\LL`) — Onde e por que ocorre alto acoplamento

O LL atual possui boa separação de camadas (`LL.Core` → `LL.Infrastructure` → `LL.App`), mas evoluiu de forma **centrada na linhagem `larp-amd`**. A cada novo fork (`LarpCity`, `LarpCity Neo`, `VODKA`, `MiniXS`, `VIctory Bogdy`), peculiaridades específicas vazaram para o domínio, infraestrutura e ViewModels. Uma busca estática no código identificou **referências diretas a runtimes específicos espalhadas por 30 arquivos C#**.

| Gargalo Estrutural | Onde aparece no código | Por que exige mudança no código-fonte a cada novo runner |
|---|---|---|
| **Identificadores e famílias fechadas** | [RuntimeManifest.cs](file:///e:/LL/src/LL.Core/Runtimes/RuntimeManifest.cs), [RuntimeAdapters.cs](file:///e:/LL/src/LL.Core/Runtimes/RuntimeAdapters.cs), [RuntimeLaunchPlanning.cs](file:///e:/LL/src/LL.Core/Runtimes/RuntimeLaunchPlanning.cs) | `RuntimeIds` define constantes estáticas para cada fork (`LarpAmd`, `LarpCity`, `LarpCityNeo`, `Vodka`, `MiniXS`, `VictoryBogdy`). `RuntimeAdapterFamily` é um `enum` fechado (`GenericLarp`, `LarpAmd`, `LarpCity`) que dita branches em `RuntimeLaunchPlanner`, `LarpOptionsEnvironment` e `LarpCityGuidance`. |
| **Explosão de feature flags em `RuntimeCapabilities`** | [RuntimeManifest.cs](file:///e:/LL/src/LL.Core/Runtimes/RuntimeManifest.cs#L204-L227), [GraphicsViewModel.cs](file:///e:/LL/src/LL.App/ViewModels/GraphicsViewModel.cs#L327-L337), [ControlsViewModel.cs](file:///e:/LL/src/LL.App/ViewModels/ControlsViewModel.cs#L289-L292) | São **12 booleans ad-hoc** (`SupportsCardBudgetFlag`, `SupportsLangFlag`, `SupportsDittoSrUpscaler`, `MfgUnlockerTakesDllPath`, etc.) mais `UnreadEnvironment` (`LARP_ANTILAG2`, `LARP_FG_HUDLESS`, `LARP_MOUSE_SENS`). Qualquer nova flag de um fork exige alterar C# no parser, no planner e na visibilidade das telas `GraphicsView`/`ControlsView`. |
| **Acúmulo de casos especiais no runner e instalador** | [LarpProcessRunner.cs](file:///e:/LL/src/LL.Infrastructure/Execution/LarpProcessRunner.cs), [LarpUpdateService.cs](file:///e:/LL/src/LL.Infrastructure/Updates/LarpUpdateService.cs), [RuntimePackageSetup.cs](file:///e:/LL/src/LL.Infrastructure/Updates/RuntimePackageSetup.cs) | Cada padrão novo de empacotamento/execução exigiu novos blocos em C#: scripts pós-instalação para VODKA (`scripts/get-runtimes.ps1`), `.exe` avulso com subcomando `get-d3d12` para MiniXS, arquivos divididos `.zip.001` + `pwsh` (`scripts/PLAY_AMD.ps1`) para VIctory Bogdy. |
| **Ausência de delegação para launcher nativo** | [vodka.json](file:///e:/LL/runtimes-catalog/vodka.json), [LarpProcessRunner.cs](file:///e:/LL/src/LL.Infrastructure/Execution/LarpProcessRunner.cs#L156-L189) | Embora [vodka.json](file:///e:/LL/runtimes-catalog/vodka.json) reconheça `vodka-launcher.exe` como assinatura de detecção, o LL sempre tenta executar `vodka.exe` diretamente e injetar `LARP_*`, competindo com o launcher oficial do runtime em vez de delegar a ele. |
| **Isolamento de configuração via *SwapIn/SwapOut*** | [RuntimeConfigIsolation.cs](file:///e:/LL/src/LL.Core/Runtimes/RuntimeConfigIsolation.cs), [LarpProcessRunner.cs](file:///e:/LL/src/LL.Infrastructure/Execution/LarpProcessRunner.cs#L199-L221) | Como todos os runtimes apontam `LARP_DATA_DIR` para a mesma pasta `data/`, o LL precisa copiar `settings.ini`/`title-values.ini` para dentro de `data/` antes de abrir o jogo e recolher via SHA-256 em `.ll-config-owner.json` no `finally`. É frágil em quedas abruptas, concorrência e runtimes que criam arquivos extras no diretório de dados. |
| **Backup de saves e updates pouco transacionais** | [ZipSaveBackupService.cs](file:///e:/LL/src/LL.Infrastructure/Saves/ZipSaveBackupService.cs), [LarpUpdateService.cs](file:///e:/LL/src/LL.Infrastructure/Updates/LarpUpdateService.cs) | Backups são `.zip` completos em `backups/saves/` sem leitura de slots de save, sem descoberta de saves em outros launchers e com restauração que remove pastas antes de mover o staging (sem rollback atômico no mesmo volume). Updates não fazem snapshot prévio dos saves e o sync online do catálogo usa `GitHub Contents API` (1 chamada por arquivo, sujeito a rate-limit de 60 req/h). |

---

### 1.2 Análise do VODKA Launcher (`E:\repos\git.vodka.build--skuza--vodka\launcher`) — Padrões aproveitáveis

A inspeção revelou que o VODKA Launcher é um aplicativo **Tauri v2** composto por **frontend em TypeScript puro + Vite 7** ([package.json](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/package.json), sem frameworks pesados como React/Angular) e **backend nativo em Rust** ([Cargo.toml](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/Cargo.toml), Win32 via crate `windows` e Linux via `rustix`).

Padrões de altíssimo valor para absorver no sucessor do LL:

1. **Design System minimalista baseado em 14 tokens semânticos** ([theme.css](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src/theme.css), [shell.css](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src/shell.css), [style.css](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src/style.css)):
   - Apenas **14 tokens CSS** (`--bg`, `--bg-elevated`, `--surface`, `--surface-hover`, `--border`, `--border-strong`, `--fg`, `--fg-muted`, `--fg-subtle`, `--accent`, `--accent-fg`, `--ok`, `--warn`, `--danger`) alimentam 9 temas (`ember`, `obsidian`, `paper`, `vice`, `ocean`, `leonida`, `zinc`, `chalk`, `ink`) + um **Palette Studio** em tempo real.
   - **Geometria "Downhill Revived"**: moldura escura contínua (barra superior de `32px`, rail lateral de `212px`, rodapé de ação persistente de `72px` com o CTA **Play/Stop** sempre ancorado à direita) emoldurando uma página ligeiramente mais clara (`--page`), divisores hairline de `1px`, tipografia `Archivo` com `tabular-nums`, splash SVG animado (`483ms`) com suporte a `prefers-reduced-motion`, e suporte nativo a RTL/CJK.
   - **Arquitetura de navegação enxuta** ([shell.ts](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src/shell.ts), [views.ts](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src/views.ts)): 7 abas objetivas (`Play`, `Settings`, `Benchmark`, `Saves`, `Mods`, `System`, `Logs`), badge numérico vivo em `System` somando problemas de PC + dependências pendentes, e **First-Run Setup** embutido diretamente na tela `Play` ([first-run.ts](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src/pages/first-run.ts)).
2. **Motor de Saúde do PC e Correções Guiadas (Preflight)** ([pcsetup.rs](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/src/pcsetup.rs), [checks.rs](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/src/platform/windows/checks.rs)):
   - 14+ verificações reais de ambiente antes do jogo abrir: seleção DXGI da GPU discreta (`check_gpu`), suporte DXR via Agility SDK (`check_dxr`), versão do driver NVIDIA (`check_driver`), `check_nvprofile`, `check_gpu_preference`, HAGS via WDDM 2.7 (`check_hags`), pagefile/RAM/canais de memória (`check_pagefile`, `check_memory`, `check_memory_channels`), remappers conflitantes (`check_controllers`), overlays (`check_overlays`), fingerprint de shader pack (`check_shader_replace`), integridade do jogo (`check_game_files`/`check_game_executable`) e ajuste de VRAM (`check_preset`).
   - Cada correção crítica passa por **preview/revisão explícita** antes de aplicar (incluindo UAC controlado em PowerShell oculto com detecção de cancelamento `exit 1223`).
3. **Bootstrap declarativo de dependências (Runtimes/SDKs) e Shaders** ([runtimes.rs](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/src/runtimes.rs), [system.ts](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src/pages/system.ts), [preparation.rs](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/src/process/preparation.rs)):
   - Pacotes declarativos (Direct3D 12 Agility SDK, SDL3, DLSS, DLSS RR, Reflex 2, etc.) verificados por **SHA-256 arquivo a arquivo**, separados em *"Recommended for your GPU"* e *"Optional"*, com opção de *Repair* e *Import file…* offline.
   - Preparação de shaders dedicada (`fast` / `balanced` / `full`) com parsing estruturado de stdout/stderr + fallback em `LARP_LOG_FILE`, ETA, detecção de limite de commit do Windows e fila **"Play when done"**.
4. **Saves atômicos e Instalador Transacional** ([SAVES.md](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/SAVES.md), [backup.rs](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/src/save_import/backup.rs), [install.rs](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/src/updater/install.rs)):
   - Backups de saves no mesmo volume via `rename` atômico (`saves-backup-v1-<nanos>/{backup.json,saves/}`), **nunca apagados automaticamente**, validação de slots legíveis, descoberta automática de saves em outros launchers e rollback automático se a troca falhar.
   - Instalador que valida todo o pacote antes de tocar o disco, bloqueia symlinks/junctions inesperados, substitui o executável principal primeiro (para falhar limpo se o jogo estiver aberto) e mantém `undo()` byte-verificado em caso de erro.
   - Encerramento gracioso de processos ([launch.rs](file:///e:/repos/git.vodka.build--skuza--vodka/launcher/src-tauri/src/platform/windows/launch.rs)): `CREATE_NO_WINDOW`, `WM_CLOSE` com janela de graça de 5s (`CLOSE_GRACE`) para drenar saves/cache antes de `kill()`.

---

## 2. Recomendação de Stack

> **Premissa mantida:** **Electron** continua descartado pelo alto consumo de RAM/VRAM (~200–350 MB ociosos com Chromium embarcado competindo com jogos D3D12).

Abaixo está a avaliação objetiva das três opções viáveis:

| Critério | **Opção 1: Tauri v2 (TypeScript/Vite + Rust)** ⭐ | **Opção 2: Híbrida (UI TypeScript/Vite + Backend C# .NET 10 via Photino.NET)** | **Opção 3: Manter C# (.NET 10) + Avalonia UI 11** |
|---|---|---|---|
| **Fidelidade visual ao VODKA** | **Máxima (100%).** Usa exatamente CSS moderno (`color-mix`, `:popover-open`, 14 tokens, `Archivo`, SVG morph, Palette Studio) sem tradução para XAML. | **Máxima (100%).** Mesmo frontend TS/CSS/Vite da Opção 1. | **Média/Trabalhosa.** Replicar `color-mix`, popovers, Palette Studio dinâmico e layout fluido em AXAML exige muito boilerplate. |
| **Performance & Footprint** | **Excelente.** Binário final ~10–15 MB; ~40–65 MB RAM (usa WebView2 no Windows e WebKitGTK no Linux — sem Chromium embarcado). | **Muito boa.** ~55–90 MB RAM; binário self-contained .NET ~50–70 MB. | **Muito boa.** ~50–80 MB RAM; binário self-contained .NET + Skia ~70–100 MB. |
| **Integração OS (Windows/Linux)** | **Nativa de 1ª classe.** Crates oficiais `windows` (DXGI, WDDM, Job Objects, Registry, D3D12 Tier) e `rustix`; mesma linguagem dos próprios runtimes (`larp`/`vodka`). | **Boa**, mas exige P/Invoke (`CsWin32`) para DXGI/WDDM/Job Objects e bridge IPC manual sobre Photino.NET. | **Boa**, mas com os mesmos custos de P/Invoke no Windows e menos recursos prontos de janela/single-instance/dialog que Tauri. |
| **Manutenção & Ecossistema** | Plugins oficiais Tauri v2 (`dialog`, `single-instance`, `updater`, empacotamento NSIS/MSI/AppImage/deb). Exige conforto com **TS + Rust**. | Ecossistema Photino menor (sem plugins prontos de single-instance, window-state ou bundler desktop maduro); bridge JSON-RPC própria. | Stack única em C#; reaproveita parte do `LL.Core`, porém carrega a inércia de UI/XAML e ViewModels verbosos. |
| **Aderência à Referência VODKA** | **Direta.** Permite portar/adaptar padrões de `pcsetup`, `save_import`, `theme.css` e `shell.css` quase 1:1. | **Alta na UI**, reescrita completa no backend em C#. | **Baixa.** Exige reescrever UI e backend em paradigmas diferentes da referência. |

### Veredito Recomendado
- **Recomendação Principal — Opção 1: Tauri v2 (`TypeScript + Vite` no frontend + `Rust` no backend).**
  - Entrega a identidade visual e ergonomia do VODKA com fidelidade total, binário ultra-leve, zero overhead de Electron, integração Win32/Linux de nível de sistema operacional (DXR, WDDM, HAGS, Pagefile, NTFS Junctions, Job Objects) e testabilidade rápida (`cargo test` + `node --test`).
  - **UI Framework no frontend:** manter **TypeScript modular leve (Vanilla TS ou Svelte 5 — recomendo Vanilla TS ou Svelte 5 com zero runtime pesado)**. Se o foco for máxima proximidade e zero abstrações desnecessárias, Vanilla TS + componentes tipados (como VODKA) ou **Svelte 5** (compila para DOM direto sem Virtual DOM, tornando formulários declarativos de Catálogo V2 muito mais simples de manter que `innerHTML` manual!). **Sugestão:** **Svelte 5 + TypeScript + Vite** sobre o mesmo CSS de 14 tokens do VODKA — mantém o peso próximo de zero e elimina o risco de bugs de sincronização manual de DOM em telas complexas (multi-runtime, catálogos dinâmicos, formulários schema-driven).
- **Alternativa caso você prefira manter 100% C# no backend:** **Opção 2 (Híbrida: Svelte 5/TS + Backend `.NET 10` via Photino.NET / IPC local)** — entrega a mesma UI do VODKA evitando Rust, com o trade-off de precisarmos construir a camada de empacotamento/single-instance/IPC manualmente.

---

## 3. Arquitetura Alvo e Estrutura de Pastas

### 3.1 Organização no Mesmo Repositório Git (`E:\LL`)

O sucessor (**Beyound Larp**) viverá isolado em uma nova pasta raiz (`beyound-larp/`) enquanto o LL atual (`src/`, `tests/`, `runtimes-catalog/`) permanece intacto e compilando até a virada de chave:

```text
E:\LL\
├── src/                        # LL v1 (legado C#/Avalonia - congelado em modo manutenção)
├── tests/                      # Testes do LL v1
├── runtimes-catalog/           # Catálogo V1 (mantido durante a transição)
├── catalog/
│   ├── schema/
│   │   └── runtime-v2.schema.json   # JSON Schema oficial do Catálogo V2 (validado no CI)
│   └── v2/
│       ├── index.json               # Índice assinado/versionado com SHA-256 de cada manifesto
│       ├── larpcity.json
│       ├── larpcity-neo.json
│       ├── vodka.json
│       ├── minixs.json
│       ├── victory-bogdy.json
│       └── larp-amd.json
└── beyound-larp/               # Novo Launcher — Beyound Larp (Sucessor do LL)
    ├── package.json
    ├── vite.config.ts
    ├── index.html
    ├── locales/                # JSON UTF-8 externos (pt-BR.json, en-US.json...) carregáveis sem recompilar
    ├── src/                    # Frontend (TypeScript + CSS Design System 14 tokens)
    │   ├── styles/             # tokens.css, shell.css, components.css, splash.css
    │   ├── lib/                # ipc.ts (bridge tipada), i18n.ts, theme.ts, store.ts
    │   ├── components/         # DynamicOptionForm (schema-driven), RuntimeSwitcher, PreflightCard, Modal
    │   └── pages/              # play, runtimes, settings, saves, system, logs
    └── src-tauri/              # Backend nativo em Rust (Tauri v2)
        ├── Cargo.toml
        ├── tauri.conf.json
        └── src/
            ├── catalog/        # Parser V2, Migrador V1->V2, Sync via index.json + ETag/SHA-256
            ├── core/           # Domínio puro (modelos, políticas de canal, resolução de templates)
            ├── isolation/      # Provisionamento de ambiente isolado por runtime + Save Vault junctions
            ├── launcher/       # Motor de estratégias: DirectCli | Script | DelegateNativeLauncher
            ├── installer/      # Download resumível/multi-parte, SHA-256 obrigatório, staging + undo transacional
            ├── deps/           # Verificador/instalador declarativo de dependências (Agility SDK, SDL3, DLSS, FSR)
            ├── preflight/      # Saúde do PC (GPU, DXR, HAGS, Pagefile, Driver, Overlays, Integridade CYBERLEEK)
            ├── saves/          # Save Vault: detecção multi-launcher, leitura de slots, backups atômicos v1
            ├── platform/       # windows/ (Win32/DXGI/WDDM/JobObjects/Junctions) e linux/ (Proton/Wine/Symlinks)
            └── commands/       # Endpoints Tauri finos (sem regra de negócio)
```

### 3.2 Pilares Arquiteturais Fundamentais

#### A. Extensibilidade Orientada a Dados (Impacto Zero no Código para Novos Runners)
Em vez de `RuntimeIds`, `RuntimeAdapterFamily` e 12 booleans em `RuntimeCapabilities`, o núcleo implementa **5 motores genéricos composáveis**, todos dirigidos 100% pelo manifesto do Catálogo V2:
1. **Provider Engine** (`github`, `forgejo`, `direct-url`): busca releases e checksums.
2. **Package Engine** (`zip`, `split-zip`, `single-exe`): baixa, valida SHA-256, extrai atomicamente, aplica `incremental-overlay` (protegendo arquivos do usuário) ou `replace`.
3. **Dependency Engine**: resolve pacotes de pré-requisito referenciados por ID (`agility-sdk`, `sdl3`, `dlss`, `fsr`) ou declarados inline com SHA-256, substituindo scripts frágeis sempre que possível — e ainda suportando `postInstallHook` auditável quando necessário.
4. **Launch Strategy Engine** (polimorfismo via dados, sem `if runtime == X`):
   - `delegate-launcher`: **delega a execução ao launcher nativo do runtime** (ver seção C).
   - `direct-cli`: monta argumentos e variáveis de ambiente via **templates declarativos** (`argsTemplate`, `envMap`, `iniTargets`).
   - `script`: executa um script empacotado (`pwsh` / `powershell` / `sh`) com tokens de pastas resolvidos.
5. **Declarative Settings Engine (Schema-Driven UI)**:
   - O próprio catálogo (ou um `launcher-options.json` embutido no pacote do runtime) descreve as opções configuráveis (`id`, `type`, `section`, `target: env | cli | ini`, `key`, `default`, `choices`, `gpuFilter`, `osFilter`, `dependsOn`).
   - A UI renderiza os controles dinamicamente. **Adicionar um novo fork com 15 novas variáveis de ambiente exige 0 linhas de código na UI ou no backend.**

#### B. Isolamento Verdadeiro de Runtimes (Fim do *SwapIn/SwapOut*)
```text
<WorkspaceLL>/
├── runtimes/
│   └── <runtime-id>/<channel>/<tag>/          # Binários imutáveis do runtime
├── environments/
│   └── <runtime-id>/                          # AMBIENTE 100% ISOLADO POR RUNTIME
│       ├── data/                              # LARP_DATA_DIR exclusivo deste runtime
│       │   └── 7952987A/
│       │       ├── settings.ini               # Configurações F10 exclusivas deste runtime
│       │       ├── title-values.ini           # Valores exclusivos deste runtime
│       │       └── saves -> (Junction/Link)   # Aponta para o Save Vault (ou pasta própria se modo isolado)
│       ├── config/                            # options.ini, controls.ini, user.env, launcher-config.json
│       ├── cache/                             # LARP_CACHE_DIR exclusivo (zero conflito de shaders/DStorage)
│       └── logs/                              # Logs isolados por runtime e sessão
└── vault/
    └── 7952987A/                              # SAVE VAULT CENTRAL
        ├── profiles/
        │   ├── default/saves/                 # Perfil de save ativo compartilhado
        │   └── <profile-name>/saves/          # Perfis alternativos (ex: "Testes Neo", "Campanha 100%")
        └── backups/
            └── saves-backup-v1-<nanos>/       # Snapshots imutáveis no mesmo volume (atomic rename)
                ├── backup.json                # Metadados: motivo, runtime origem, contagem de slots legíveis
                └── saves/
```
- **Por que isso resolve o problema pela raiz:**
  - `settings.ini`, `options.ini`, `controls.ini`, `cache/` e `logs/` pertencem exclusivamente a `environments/<runtime-id>/`. Nenhum runtime jamais sobrescreve a configuração de outro, mesmo em caso de crash ou fechamento forçado do launcher.
  - No Windows, `Directory Junction` (`MKLINK /J` via Win32 `DeviceIoControl`) **não exige privilégios de administrador**, permitindo compartilhar o mesmo Save Vault entre runtimes mantendo o resto de `data/` 100% segregado.
  - O usuário pode escolher por runtime: **"Usar Save Vault compartilhado"** (padrão) ou **"Isolar saves deste runtime"** (ex.: para forks experimentais que podem corromper saves).
  - Fallback automático para sistemas de arquivos sem junction/symlink (ex.: exFAT): sincronização atômica pré/pós-sessão com lockfile e backup prévio.

#### C. Delegação para Launcher Nativo
Quando um runtime possui seu próprio launcher (ex.: `vodka-launcher.exe`), o Catálogo V2 declara a estratégia `delegate-launcher`:
- **Comportamento ao clicar em Jogar:**
  1. Executa verificações de preflight críticas configuradas pelo usuário (integridade do jogo, espaço em disco, backup automático pré-sessão no Save Vault se houver alteração pendente).
  2. Prepara o ambiente isolado do runtime (junction do Save Vault e diretório de dados/cache) e, caso o catálogo declare mapeamento de paths (`handoff`), passa os caminhos via CLI args, env vars ou seed não-destrutivo de config.
  3. Inicia o launcher nativo no diretório de instalação do runtime e exibe no rodapé/Play o estado **"Delegado para `<Nome do Launcher Nativo>`"** com opção de focar a janela ou encerrar.
  4. Na aba **Settings**, quando o modo ativo for `delegate-launcher`, a UI oculta automaticamente abas de gráficos/controles redundantes e exibe um aviso claro: *"Este runtime gerencia suas configurações através do próprio launcher nativo"*, oferecendo um botão de override opcional (*"Executar binário direto (Avançado)"*) somente se o catálogo também declarar uma estratégia `fallback` (`direct-cli`).

#### D. Fluxo de Instalação Resiliente e Gerenciamento de Saves Aprimorado
- **Instalação Transacional (inspirado no `updater/install.rs` do VODKA):**
  1. Resolução prévia do digest SHA-256 obrigatório antes de baixar arquivos grandes.
  2. Download resumível (`Range` HTTP + arquivo `.part`) com suporte nativo a pacotes multi-parte (`.001`, `.002`...).
  3. **Snapshot automático de saves** antes de aplicar atualizações *in-place* ou *replace* (se o backup falhar, a instalação aborta).
  4. Extração em staging no mesmo volume + validação anti-ZipSlip, bloqueio de symlinks/junctions maliciosos e verificação de arquivos obrigatórios (`executables`).
  5. Troca atômica com registro de operações e **rollback automático** em caso de falha ou arquivo bloqueado por processo em execução.
  6. Execução automática do **Dependency Engine** (verifica/baixa Agility SDK, SDL3, DLSS, FSR com SHA-256) e sinalização de impacto no cache de shaders.
- **Save Vault (inspirado no `SAVES.md` do VODKA):**
  - Descoberta automática de pastas de save existentes (LL v1 `data/`, VODKA, LarpCity, pastas locais importadas) em discos fixos.
  - Leitura e contagem de **slots legíveis** + data do save mais recente antes de importar ou restaurar.
  - Backups imutáveis (`saves-backup-v1-<nanos>/`), **nunca deletados automaticamente**, com restauração em 1 clique e botão *Desfazer restauração*.
  - Validação de escrita real (arquivo de teste) antes de trocar a pasta de saves ativa.

#### E. Identidade Visual e Experiência de Usuário (Padrão VODKA)
- Adoção fiel da arquitetura visual do VODKA:
  - **14 tokens CSS semânticos** com temas embutidos (incluindo o tema signature **Vice / PortWatch** como opção ao lado de **Ember**, **Obsidian**, **Paper**, **Leonida**) + **Palette Studio** interativo.
  - **Shell 3 zonas**: barra de título limpa (com seletor rápido do **Runtime Ativo** + status `DOWN`/atualização), rail lateral colapsável com 6–7 abas (`Play`, `Runtimes`, `Settings`, `Saves`, `System`, `Logs`), e **rodapé de ação fixo** com informações vitais do runtime ativo + botão **Jogar / Preparar Shaders / Abrir Launcher Nativo**.
  - **First-Run embutido na tela Play**: 4 passos lineares e não-bloqueantes (Pasta do Jogo + Integridade `CYBERLEEK` → Escolher/Instalar Runtime → Importar Saves → Saúde do PC / Shaders).

---

## 4. Especificação do Catálogo V2

### 4.1 Comparação Direta: Catálogo V1 vs. Catálogo V2

| Dimensão | Catálogo V1 (Atual) | Catálogo V2 (Proposto) |
|---|---|---|
| **Identificação de lógica** | `adapterFamily` (`larp-amd` / `larpcity` / `generic-larp`) acoplado a classes C#. | **Removido.** Substituído por estratégias declarativas (`launch.mode`, `config.schema`, `update.mode`). |
| **Capabilities** | 12+ booleans soltos (`supportsReflexModes`, `mfgUnlockerTakesDllPath`...). | **Removido.** O que o runtime suporta é derivado diretamente da presença de blocos (`launch`, `dependencies`, `config`, `shaderPrep`). |
| **Delegação a Launcher Nativo** | Inexistente. | Suporte nativo via `launch.mode: "delegate-launcher"` (+ `fallback` opcional). |
| **Opções de Configuração** | Mistura de `LaunchProfile` fixo + `unreadEnvironment` (lista negra!) + `extraOptions` + `launcher-options.json`. | **Lista branca declarativa unificada (`config.options` ou `config.externalSchemaFile`)** com `target` (`env`, `cli`, `ini`), filtros de OS/GPU e `dependsOn`. |
| **Dependências (DLLs/SDKs)** | Apenas `setup.script` (PowerShell externo opaco). | **Pacotes declarativos com SHA-256** (`dependencies: ["agility-sdk", "sdl3", ...]`) + fallback opcional para `postInstall` quando o fork exigir script próprio. |
| **Sincronização Online** | Consulta diretório via GitHub Contents API (N+1 requisições). | **`catalog/v2/index.json`** único com versão, timestamp e SHA-256 de cada arquivo (1 requisição com `If-None-Match` / `ETag`; só baixa manifestos alterados). |
| **Status / Ciclo de vida** | Apenas `down: bool` e `experimental: bool`. | `status: "active" \| "down" \| "deprecated" \| "experimental"` + `statusNotice` localizado opcional. |

### 4.2 Exemplo Prático 1 — Runtime com Delegação para Launcher Nativo (`catalog/v2/vodka.json`)

```json
{
  "$schema": "../schema/runtime-v2.schema.json",
  "schemaVersion": 2,
  "id": "vodka",
  "name": "VODKA",
  "shortName": "VODKA",
  "status": "active",
  "source": {
    "provider": "forgejo",
    "baseUrl": "https://git.vodka.build",
    "owner": "skuza",
    "repo": "vodka",
    "homepage": "https://git.vodka.build/skuza/vodka"
  },
  "channels": [
    {
      "id": "windows-x64",
      "labelKey": "channel.windows_x64",
      "os": ["windows"],
      "gpu": ["nvidia", "amd"],
      "assets": {
        "full": { "pattern": "^vodka-win64\\.zip$", "format": "zip" },
        "checksums": ["SHA256SUMS.txt"]
      }
    }
  ],
  "detection": {
    "priority": 120,
    "markersAny": ["vodka-launcher.exe", "vodka.exe"],
    "versionRegex": "v\\d+\\.\\d+\\.\\d+"
  },
  "isolation": {
    "mode": "dedicated-env",
    "saveVaultMode": "junction-default",
    "titleId": "7952987A"
  },
  "dependencies": {
    "required": ["d3d12-agility-1.620.2", "sdl3-3.4.20"],
    "optionalByGpu": {
      "nvidia": ["dlss-310.9.16", "dlss-rr-310.9.16", "dlss-latewarp-310.7"],
      "amd": ["fsr-dx12"]
    }
  },
  "launch": {
    "primary": {
      "mode": "delegate-launcher",
      "executable": "vodka-launcher.exe",
      "workingDir": "{installDir}",
      "handoff": {
        "mode": "working-dir-only",
        "singleInstance": true
      }
    },
    "fallback": {
      "mode": "direct-cli",
      "executable": "vodka.exe",
      "workingDir": "{installDir}",
      "args": ["run", "{gameExe}", "--execute"],
      "clearEnvPrefixes": ["LARP_", "VODKA_"],
      "env": {
        "LARP_DATA_DIR": "{dataDir}",
        "LARP_CACHE_DIR": "{cacheDir}"
      }
    }
  },
  "shaderPrep": {
    "supported": true,
    "executable": "vodka.exe",
    "argsByMode": {
      "fast": ["prepare-shaders", "{gameDir}"],
      "balanced": ["prepare-shaders", "{gameDir}", "--prepare-mode", "balanced"],
      "full": ["prepare-shaders", "{gameDir}", "--pipelines"]
    }
  },
  "config": {
    "managedByNativeLauncher": true,
    "options": []
  },
  "changelog": {
    "shaderImpact": {
      "scopeRegex": "first\\s+launch\\s+after\\s+upgrading",
      "fullRegex": "full\\s+(?:shader\\s+)?(?:cache\\s+)?rebuild|cache\\s+is\\s+(?:discarded|invalidated)",
      "partialRegex": "re-?translat|\\d[\\d,]*\\s+of\\s+[\\d,]*\\d\\s*\\)?\\s*(?:pipelines|programs)",
      "noneRegex": "no\\s+shader\\s+(?:cache\\s+)?(?:impact|changes?)"
    }
  }
}
```

### 4.3 Exemplo Prático 2 — Runtime Multi-Canal com Config Declarativa (`catalog/v2/larpcity.json`)

```json
{
  "$schema": "../schema/runtime-v2.schema.json",
  "schemaVersion": 2,
  "id": "larpcity",
  "name": "LarpCity",
  "shortName": "LarpCity",
  "status": "active",
  "source": {
    "provider": "forgejo",
    "baseUrl": "https://git.larpcity.xyz",
    "owner": "larpcity",
    "repo": "larp",
    "homepage": "https://git.larpcity.xyz/larpcity/larp"
  },
  "channels": [
    {
      "id": "windows-nvidia",
      "labelKey": "channel.windows_nvidia",
      "os": ["windows"],
      "gpu": ["nvidia"],
      "tagExcludeRegex": "-(amd|arc|linux)",
      "assets": {
        "full": { "pattern": "^larp-v.*-windows(?:-nvidia)?-FULL\\.zip$", "format": "zip" },
        "update": { "pattern": "^larp-v.*-windows(?:-nvidia)?-UPDATE\\.zip$", "format": "zip", "preservePaths": ["user.env", "data/**"] },
        "checksums": ["SHA256SUMS.txt", "sha256.txt"]
      }
    },
    {
      "id": "windows-amd",
      "labelKey": "channel.windows_amd",
      "os": ["windows"],
      "gpu": ["amd"],
      "tagIncludeRegex": "(^v\\d+\\.\\d+\\.\\d+$|-amd)",
      "assets": {
        "full": { "pattern": "^larp-v.*-windows-amd-FULL\\.zip$", "format": "zip" },
        "update": { "pattern": "^larp-v.*-windows-amd-UPDATE\\.zip$", "format": "zip", "preservePaths": ["user.env", "data/**"] },
        "checksums": ["SHA256SUMS.txt", "sha256.txt"]
      }
    }
  ],
  "isolation": {
    "mode": "dedicated-env",
    "saveVaultMode": "junction-default",
    "titleId": "7952987A"
  },
  "launch": {
    "primary": {
      "mode": "direct-cli",
      "executableCandidates": ["bin/larp.exe", "larp.exe"],
      "workingDir": "{installDir}",
      "args": ["run", "{gameExe}", "--execute", "--console", "{opt:console}"],
      "clearEnvPrefixes": ["LARP_"],
      "userEnvFile": "user.env",
      "env": {
        "LARP_DATA_DIR": "{dataDir}",
        "LARP_CACHE_DIR": "{cacheDir}"
      }
    }
  },
  "config": {
    "externalSchemaFile": "bin/launcher-options.json",
    "options": [
      { "id": "console", "section": "graphics", "type": "enum", "choices": ["series-x", "series-s"], "default": "series-x", "target": { "kind": "template" }, "labelKey": "opt.console" },
      { "id": "card_budget", "section": "graphics", "type": "int", "min": 1024, "max": 65536, "optional": true, "target": { "kind": "cli-flag", "flag": "--card-budget" }, "labelKey": "opt.card_budget" },
      { "id": "no_tearing", "section": "graphics", "type": "bool", "default": false, "target": { "kind": "env", "key": "LARP_NO_TEARING", "trueValue": "1", "falseValue": "0" }, "labelKey": "opt.no_tearing" },
      { "id": "nv_cvv", "section": "graphics", "type": "bool", "default": false, "gpu": ["nvidia"], "target": { "kind": "env", "key": "LARP_CVV", "trueValue": "1", "falseValue": "0" }, "labelKey": "opt.nv_cvv" },
      { "id": "pack_copies", "section": "graphics", "type": "bool", "default": true, "gpu": ["amd"], "target": { "kind": "env", "key": "LARP_PACK_COPIES", "trueValue": "1", "falseValue": "0" }, "labelKey": "opt.pack_copies" }
    ]
  }
}
```

### 4.4 Estratégia de Transição e Compatibilidade V1 → V2
1. **Leitor Dual com Migrador em Memória (`CatalogV1ToV2Adapter`):**
   - Ao ler manifestos locais adicionados por usuários na pasta do workspace, o loader inspeciona `schemaVersion`.
   - Se `schemaVersion === 1`, converte automaticamente para o modelo interno V2 (mapeando `adapterFamily`, `capabilities`, `packageLayout.launch`, `extraOptions`) e exibe um badge não-bloqueante *"Catálogo V1 (compatibilidade)"* na tela de Runtimes.
2. **Coexistência no Git e Sync Online:**
   - `runtimes-catalog/` permanece intacto para usuários do LL v1 (`0.7.x`) não quebrarem o sync online existente.
   - `catalog/v2/` + `catalog/v2/index.json` alimentam exclusivamente o LL v2, validados por JSON Schema no GitHub Actions em toda PR.
3. **Importação de Workspace do LL v1:**
   - No primeiro boot do LL v2, um assistente detecta automaticamente a pasta do workspace do LL v1 (`user-settings.json`, `data/`, `runtimes/`, `backups/saves/`), **importa os saves de forma não-destrutiva para o Save Vault** e cadastra o caminho do jogo e instalações locais existentes sem alterar o LL v1.

---

## 5. Roadmap Faseado

### Fase 0 — Fundação, Decisões e Scaffolding (1 semana)
- **Objetivo:** Congelar o contrato do projeto novo dentro de `beyound-larp/` e `catalog/v2/`.
- **Entregas:**
  - Decisões aprovadas e congeladas: **Beyound Larp** em `beyound-larp/` com stack **Tauri v2 (`Rust` + `TypeScript` / `Svelte 5` + `Vite`)**.
  - Criação de `catalog/schema/runtime-v2.schema.json`, `catalog/v2/index.json` e tradução dos 6 catálogos atuais para V2.
  - Scaffolding do app em `beyound-larp/` com sistema de 14 tokens CSS (temas `vice`, `ember`, `obsidian`, `paper`), shell 3 zonas (titlebar, rail lateral, rodapé persistente), i18n externo (`pt-BR.json`, `en-US.json`) e workflow de CI dedicado para `beyound-larp/` (Windows + Linux).
- **Validação:** Build verde no CI (Windows + Linux), validação automática dos 6 catálogos contra o JSON Schema e teste de contraste dos temas.
- **Risco:** Divergência entre WebView2 (Windows) e WebKitGTK (Linux) em CSS moderno (`popover`, `color-mix`). *Mitigação:* testar ambos no CI e usar fallbacks CSS onde necessário.

### Fase 1 — MVP Funcional: Catálogo V2, Isolamento e Delegação Nativa (2 semanas)
- **Objetivo:** Conseguir selecionar o jogo, instalar/importar um runtime, isolar seu ambiente e iniciar o jogo (tanto por CLI direta quanto delegando para launcher nativo).
- **Entregas:**
  - Motor de Catálogo V2 (bundled + sync online via `index.json` com ETag/SHA-256 + overrides do usuário + adaptador V1→V2).
  - Provisionador de ambientes isolados (`environments/<runtime-id>/`) com NTFS Junction / Symlink para o Save Vault.
  - **Launch Strategy Engine** completo: `delegate-launcher` (testado com `vodka-launcher.exe`), `direct-cli` (com templates) e `script` (PowerShell/sh), além de encerramento gracioso com janela de graça (`CLOSE_GRACE`).
  - Telas **Play** (com First-Run guiado), **Runtimes** (lista, status `active/down/experimental`, adicionar pasta local) e **Logs** (streaming ao vivo).
- **Validação:** Testes automatizados de contrato cobrindo as 3 estratégias de launch + teste manual iniciando um runtime via delegação nativa e outro via CLI direta confirmando `settings.ini` 100% isolados.
- **Risco:** Permissões ou sistemas de arquivos sem suporte a Junction/Symlink (exFAT/rede). *Mitigação:* detector de capacidade do volume com fallback automático para sincronização atômica pré/pós-sessão.

### Fase 2 — Preparação de Ambiente, Saúde do PC e Dependências (2 semanas)
- **Objetivo:** Trazer o nível de confiabilidade pré-execução do VODKA para todos os runtimes do catálogo.
- **Entregas:**
  - **Preflight / System Health Engine**: checks de GPU/DXGI, DXR Tier, driver NVIDIA, HAGS, Pagefile, RAM/canais, overlays/remappers conflitantes, e integração da **validação de integridade do jogo (`CYBERLEEK`)** com cache persistente de data/resultado e relatório de divergências.
  - Fluxo de **remediação guiada** (preview antes de aplicar + UAC seguro no Windows).
  - **Dependency Engine declarativo**: catálogo de dependências (`d3d12-agility`, `sdl3`, `dlss`, `dlss-rr`, `fsr`) verificado por SHA-256 com filtro por GPU, download com progresso e importação offline.
  - Suporte a **Shader Preparation** declarativo (`shaderPrep` no catálogo) com fila *"Iniciar jogo ao concluir"*.
- **Validação:** Testes unitários de todos os parsers/heurísticas de preflight + verificação em máquina Windows real (GPU AMD/NVIDIA) e Linux.
- **Risco:** Falso positivo em checks de driver/HAGS ou UAC bloqueado por antivírus. *Mitigação:* todos os checks críticos possuem status `warn` vs `bad` claro, nunca travam o botão Jogar sem motivo real, e toda alteração elevada exige confirmação explícita com preview.

### Fase 3 — Instalador Transacional, Save Vault e Migração do LL v1 (2 semanas)
- **Objetivo:** Tornar atualizações e saves virtualmente à prova de corrupção e oferecer migração indolor a partir do LL v1.
- **Entregas:**
  - **Instalador Transacional**: download resumível + multi-parte (`.001`), verificação SHA-256 obrigatória, staging no mesmo volume, detecção de binário bloqueado, `incremental-overlay` preservando arquivos do usuário, `replace` com rollback automático em caso de erro.
  - **Save Vault completo**: detecção de saves de outros launchers (LL v1, VODKA, LarpCity), contagem de slots legíveis, múltiplos perfis de save, backups imutáveis (`saves-backup-v1-<nanos>`), auto-backup antes de updates/importações e restauração com *Desfazer*.
  - **Assistente de Migração LL v1 → LL v2**: importa configurações básicas, pasta do jogo e saves do LL v1 de forma 100% não-destrutiva.
- **Validação:** Testes de falha injetada (disco cheio, arquivo bloqueado, ZIP corrompido, queda simulada entre `rename`s) garantindo integridade intacta dos saves e instalações.
- **Risco:** Incompatibilidade de formato de container de save entre builds futuras do título. *Mitigação:* parser de slots tolerante a versões (trata containers desconhecidos como opacos preservando o arquivo intacto no backup).

### Fase 4 — Configurações Declarativas, Paridade Final e Substituição do LL v1 (1–2 semanas)
- **Objetivo:** Atingir paridade completa de recursos e preparar o release oficial que substitui o LL v1.
- **Entregas:**
  - **Schema-Driven Settings UI**: renderização dinâmica de `config.options` + suporte nativo a `launcher-options.json` embutido em runtimes, com busca, filtro *"Apenas alterados"*, presets por VRAM, perfis nomeados/exportáveis e **Palette Studio**.
  - Auto-atualização do próprio launcher (assinada/verificada por SHA-256) + pacotes de diagnóstico sanitizados (sem PII/caminhos de usuário).
  - Pipeline de release automatizada (Windows NSIS/ZIP + Linux AppImage/tar.gz) e guia de transição no `README.md`.
  - Congelamento/arquivamento do LL v1 após período de beta da v2.
- **Validação:** Adicionar um novo runtime fictício **apenas criando um JSON em `catalog/v2/`**, sem tocar em nenhuma linha de código, e comprovar funcionamento completo (detecção, download, dependências, opções dinâmicas, isolamento e launch).

---

## 6. Registro de Decisões Aprovadas (ADRs)

Decisões confirmadas em **2026-12-24** para início da **Fase 0**:

| ID | Tema | Decisão Aprovada | Observações |
|---|---|---|---|
| **ADR-BL-001** | **Stack (Opção A)** | **Tauri v2 (`Rust` + `TypeScript` / `Svelte 5` + `Vite`)** | Máxima fidelidade ao design system do VODKA, binário leve (~10–15 MB), zero overhead de Chromium e integração nativa Win32/Linux. |
| **ADR-BL-002** | **Nome e Diretório** | Nome de exibição: **Beyound Larp** · Diretório: `beyound-larp/` (`E:\LL\beyound-larp`) | Slug em *kebab-case* (hífen em vez de espaço) adotado para compatibilidade com Cargo, Tauri e pipelines de CI no Linux e Windows. |
| **ADR-BL-003** | **Escopo do MVP (Fase 1)** | **Aprovado** | Prioriza Catálogo V2, Isolamento com Save Vault, Delegação para Launcher Nativo e UI padrão VODKA na Fase 1, antes dos checks avançados de sistema (Fase 2). |

---

## 7. Status de Execução do Roadmap

| Fase | Escopo principal | Status | Commit (`feat/beyound-larp`) | Verificação |
|---|---|---|---|---|
| **Fase 0** | Fundação, `catalog/schema/runtime-v2.schema.json`, 6 manifestos V2, scaffolding Tauri v2 + Svelte 5 + 14 tokens + i18n + CI | **Concluída** | `7968dad` | Frontend build/check OK, Node 6/6, Cargo test 2/2, Clippy 0 avisos |
| **Fase 1** | Motor de Catálogo V2 (sync ETag/SHA-256 + adaptador V1→V2), isolamento + Save Vault link, `delegate-launcher`/`direct-cli`/`script`, telas MVP | **Concluída** | `bbcdf49` | Frontend build/check OK, Node 6/6, Cargo test 14/14, Clippy 0 avisos |
| **Fase 2** | Redesign top-nav VODKA, preflight do PC + remediação guiada, integridade `CYBERLEEK`, engine de dependências SHA-256, `shaderPrep` | **Concluída** | `7fba89b` | Frontend build/check OK, Node 6/6, Cargo test 23/23, Clippy 0 avisos |
| **Fase 3** | Instalador transacional (split-zip, SHA-256, overlay/replace/rollback), Save Vault completo (perfis, backups imutáveis, desfazer), migração LL v1 | **Concluída** | `361fd52` | Frontend build/check OK, Node 6/6, Cargo test 31/31, Clippy 0 avisos |
| **Fase 4** | Opções declarativas (`launcher-options.json`, perfis nomeados, preset VRAM), Palette Studio, diagnóstico sanitizado, self-update, release CI, `beyound-larp/README.md`, correções de GPU/VRAM 64-bit/i18n no preflight e transição documental | **Concluída** | `769d668` | Frontend build/check OK, Node 6/6, Cargo test 37/37, Clippy 0 avisos |