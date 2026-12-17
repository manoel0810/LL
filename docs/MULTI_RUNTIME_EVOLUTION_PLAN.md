# LL (Larp Launcher) — Plano de Evolução Multi-Runtime (`larp-amd`, `larpcity/larp` e Derivadas)

Este documento avalia os acoplamentos atuais do **LL** ao runtime único [`iceboerg00/larp-amd`](https://github.com/iceboerg00/larp-amd) e define a arquitetura evolutiva de **backend** (`LL.Core` + `LL.Infrastructure`) e **frontend** (`LL.App`) para suportar nativamente [`larpcity/larp`](https://github.com/larpcity/larp) e permitir a adição de novos forks/derivadas (`VIda-LARP`, `larp-amd-linux`, `Darner`, builds comunitárias) com **mínima ou nenhuma alteração no código-fonte**.

---

## 1. Objetivo e Visão Arquitetural

Hoje o LL pressupõe um único repositório GitHub, um único formato de release (`.zip` único por tag), uma única árvore de instalação (`runtimes/larp/<tag>/`), um único cache compartilhado (`data/cache`) e um conjunto estático de mapeamentos CLI/`LARP_*`/`options.ini`.

A evolução proposta transforma o LL em um **launcher multi-runtime orientado por catálogo declarativo e adaptadores enxutos por família**, preservando rigorosamente todos os invariantes definidos em [`AGENTS.md`](../AGENTS.md) e [`docs/ARCHITECTURE.md`](ARCHITECTURE.md):

1. **Dependências em 3 camadas**: modelos, contratos, catálogo e adaptadores puros ficam em `LL.Core` (zero dependências de UI, HTTP ou I/O); download, extração, detecção em disco e execução ficam em `LL.Infrastructure`; interface reativa e DI ficam em `LL.App`.
2. **Extensibilidade sem frameworks pesados**: proibido introduzir MediatR, reflection IoC ou plugin engines dinâmicas; segue-se exatamente o mesmo padrão modular da **ADR-006 (`locales/*.json`)**, aplicando-o ao catálogo de runtimes.
3. **Compilação cross-platform (`.NET 10`)**: tudo deve continuar compilando e executando testes sem falhas no Windows, macOS e Linux.
4. **Fidelidade visual PortWatch VI & i18n extensível**: zero cores hex hardcoded em `Views/**/*.axaml` (tudo em `Tokens.axaml`) e zero strings hardcoded na UI. O LL passa a embarcar **dois idiomas completos**: `locales/pt-BR.json` (baseline canônico) e `locales/en-US.json` (inglês), com paridade de chaves garantida por teste (ver §6.3).
5. **BYOF & Atualizações Não-Destrutivas**: zero arquivos de jogo, chaves, firmwares ou SDKs proprietários; `data/` preservado; sem execução de scripts remotos.

---

## 2. Estudo Comparativo: `iceboerg00/larp-amd` vs. `larpcity/larp` vs. Futuros Runtimes

A comparação abaixo reflete a estrutura real observada nos dois repositórios e seus artefatos de release:

| Dimensão | `iceboerg00/larp-amd` (Atual) | `larpcity/larp` (Nova Derivada) | Futuros Runtimes (`VIda-LARP`, `Darner`, forks) |
|---|---|---|---|
| **Foco principal** | Correções/otimizações AMD Radeon Windows | Fork completo com canais dedicados para **NVIDIA**, **AMD**, **Intel Arc B-series** e **Linux/Proton** | Varia por fork (ex.: foco em Linux/SteamOS, DXVK/vkd3d-proton, experimentos de UI/memória) |
| **Estrutura de Releases GitHub** | 1 tag = 1 arquivo `.zip` principal (ex.: `larp-amd-4.6.1.zip`) | Múltiplos zips na mesma release (`v1.3.0` publica 6 zips!) + tags separadas de RC (`v1.3.1-rc.1`, `v1.3.1-amd-rc.1`, `v1.3.1-linux-rc.1`, `v1.3.1-arc-rc.1`) | 1 ou mais `.zip`/`.tar.gz`, com ou sem pré-releases e sufixos de canal |
| **Tipo de pacote** | Apenas pacote completo | **`FULL.zip`** (~133 MB, instalação completa) e **`UPDATE.zip`** (~17 MB, substitui `bin/larp.exe` sobre instalação existente sem apagar saves/cache) | Completo e/ou incremental |
| **Checksums** | Nenhum asset de checksum publicado (zip + `larp.exe` solto nas releases `v2026.12.*`) | **`SHA256SUMS.txt`** nas RCs; a estável `v1.3.0` traz os SHA-256 **apenas** numa tabela no corpo Markdown da release | `SHA256SUMS.txt`, `SHA256SUMS`, `.sha256` ou inline |
| **Impacto no Shader Cache** | Linha `Shader recompile: yes` / `no` + aviso de `wave_lanes` | Linha de resumo `Shader cache impact: one re-translation, then pipelines for 711 of 1,110 programs` e/ou seção `### Shader cache impact` (ex.: `Coming from v1.2.x: FULL, once.`); as palavras `FULL`/`NONE` também aparecem em trechos que **não** descrevem a release atual | Booleano ou tri-estado configurável por regex no manifesto |
| **Armazenamento de Cache** | `cache/` junto à instalação externa ou `data/cache` | `cache/shaders/` + `cache/pipelines/blobs-windows-v1-<adapter>-<driver>-plain`, realocável via `LARP_PIPELINE_CACHE_DIR` / `pipeline_cache_dir` | Cache isolado por runtime para evitar invalidação cruzada |
| **CLI (`larp.exe`)** | `run "<exe>" --execute [--console series-s] [--stream-budget <MB>]`, `config`, `nv-profile`, `zip-logs` | Acrescenta `--card-budget <MB>`, `--lang <TAG>`, `nv-profile` por caminho completo do `larp.exe` e `zip-logs` estendido (`static-sampl*`, `settings.ini`, logs em `logs/` e `bin/logs/`) | Subcomandos base + flags opcionais declaradas |
| **Configuração & Persistência** | `options.ini` traduzido por `launch.ps1` para `LARP_*` + `game-dir.txt` + `launcher.ini` | `options.ini` + **`settings.ini`** + **`user.env`** / **`user.ps1`** (preservados entre updates; chaves antigas como `wave_lanes` são ignoradas com warning) | `options.ini`, `.env` ou variáveis `LARP_*` diretas |
| **Variáveis `LARP_*` específicas** | `LARP_ANTILAG2`, `LARP_XESS_FG`, `LARP_AMD_LEAVE_OUT`, `LARP_AMD_GLASS_PREPASS`, `LARP_NO_LIVE_QUADS`, `LARP_HEAP_FIRST_LANE`, `LARP_HOST_MAX_WAVE`, etc. | `LARP_RESOLUTION`, `LARP_NO_TEARING`, `LARP_SKIP_INTRO`, `LARP_SKIP_BINK`, `LARP_UPSCALER` (`off\|dlss\|fsr\|dittosr`), `LARP_UPSCALER_SCALE`, `LARP_SHARPENING`, `LARP_FRAME_GENERATION` (`off\|2x..6x`), `LARP_FG_BACKEND` (`streamline`), `LARP_REFLEX` (`off\|on\|boost`), `LARP_CVV`, `LARP_PACK_COPIES`, `LARP_OWNED_SLAB`, `LARP_PIPELINE_CACHE_DIR`, `LARP_DS_TRIGGER_STRENGTH`, `LARP_DS_TOUCHPAD`, `LARP_DS_HAPTICS`, `LARP_HAPTICS_GAIN_DB`, `LARP_WIN11` | Conjunto comum + opções extras declarativas |
| **Assinaturas na pasta local** | `bin/larp.exe`, `bin/shader-replace/`, `BUILD.txt` ou `options.ini` | Além dos anteriores: `bin/streamline/`, `mfg/`, `mods/`, `FRAME-GENERATION.md`, `user.example.ps1`, `linux/run.sh`, banner de log/título `LarpCity vX.Y.Z` | Identificação automática por arquivos/regex + fallback manual |

---

## 3. Diagnóstico dos Acoplamentos no Código Atual do LL

A auditoria direta da base de código atual identificou os seguintes pontos que hoje impedem ou dificultam suportar múltiplos runtimes:

1. **Repositório único no serviço de atualização (`src/LL.Infrastructure/Updates/LarpUpdateService.cs`)**:
   - `LarpRepositoryOptions` fixa `Owner = "iceboerg00"` e `Repository = "larp-amd"` para toda a aplicação.
   - `InstallReleaseAsync` seleciona cegamente `release.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip"))`. Em uma release do `larpcity/larp` (que contém múltiplos zips para NVIDIA, AMD, Linux, Intel Arc, além de `FULL` vs `UPDATE`), isso escolheria o arquivo errado para o hardware do usuário ou aplicaria um `UPDATE.zip` sem pacote base.
   - `ResolveExpectedSha256Async` procura `<asset>.sha256` e `SHA256SUMS`, mas não reconhece **`SHA256SUMS.txt`** (padrão do `larpcity/larp`).
2. **Diretório único de runtimes e colisão de tags (`src/LL.Infrastructure/System/WorkspacePaths.cs` e `LarpRuntimeManager.cs`)**:
   - `WorkspacePaths.RuntimesDirectory` aponta para `runtimes/larp/<tag>/` sem namespace por runtime. Se dois forks usarem tags semelhantes ou se o usuário alternar canais (`v1.3.0` NVIDIA vs `v1.3.0-amd`), falta identidade estruturada `(RuntimeId, ChannelId, TagName)`.
   - `LocalLarpInstallation` e `active-runtime.json` não guardam `RuntimeId`, `ChannelId` nem `InstallMode`.
   - `ValidateExternalPackage` valida apenas a presença genérica de `bin/larp.exe`, `bin/shader-replace/` e `BUILD.txt`/`options.ini`, sem detectar a qual runtime/canal uma pasta local importada pertence.
3. **Cache compartilhado entre runtimes distintos (`src/LL.Infrastructure/Execution/LarpProcessRunner.cs`)**:
   - Em `ResolveLayoutAsync` (linha 273), todo runtime gerenciado recebe `CacheDirectory = Path.Combine(_paths.DataDirectory, "cache")`. Como `larp-amd` e `larpcity/larp` traduzem shaders de maneira diferente, compartilhar a mesma pasta `cache/` força invalidação e recompilação completa sempre que o usuário alterna entre os dois runtimes.
   - A construção das variáveis de ambiente chama diretamente o mapper estático `LarpOptionsEnvironmentMapper.Build(...)` e não suporta leitura/escrita não-destrutiva de `user.env` nem execução via `linux/run.sh` no LarpCity Linux.
4. **Modelos de domínio acoplados (`src/LL.Core/`)**:
   - `ReleaseModels.cs` (`LarpReleaseInfo`) não identifica `RuntimeId`, `ChannelId` nem distingue `FULL` vs `UPDATE`.
   - `ChangelogParser.cs` analisa apenas regex fixas do `larp-amd` (`RequiresShaderRecompile` booleano e `SuggestsWaveLanesReset`), sem modelar o tri-estado **`NONE` / `PARTIAL` / `FULL`** do `larpcity/larp`.
   - `LaunchProfile`, `LarpConfigMapper` e `LarpOptionsEnvironmentMapper` possuem um conjunto fechado de campos e mapeamentos voltados ao `launch.ps1` do `larp-amd` (ex.: `LARP_CONTROLS=auto|mnk|pad` sem tradução para diferenças como `LARP_FRAME_GENERATION`, `LARP_UPSCALER=dittosr`, `--card-budget`, `LARP_WIN11`, `LARP_CVV` ou `user.env`).
   - `UserSettings` guarda apenas um `LaunchProfile` global, sem `PreferredRuntimeId`, preferência por canal/pré-release ou perfis separados por runtime.
   - `SmartPresetEngine` e `CrashAdvisor` não recebem metadados do runtime ativo (ex.: mensagens específicas de `nv-profile` por caminho do `larp.exe` ou recomendações específicas por canal/GPU).
5. **Interface sem dimensão de Runtime/Canal (`src/LL.App/`)**:
   - `UpdatesView` / `UpdatesViewModel`: não possui seletor de Runtime, seletor de Canal (`Auto`, NVIDIA, AMD, Arc, Linux), toggle de Pré-releases/RC, indicador tri-estado de cache ou opção de atualização incremental (`UPDATE`) vs completa (`FULL`).
   - `PlayView` / `PlayViewModel`: exibe apenas badges de origem (`Baixada pelo LL` / `Pasta local`), sem exibir o runtime/canal da instalação nem alertar caso o usuário selecione um build incompatível (ex.: build NVIDIA em GPU AMD).
   - `GraphicsView` / `ControlsView`: campos fixos sem *capability gating* por runtime nem renderização de opções extras específicas do fork.
   - `FirstRunWizardViewModel` e `SettingsView`: o assistente inicial lista releases de apenas um runtime, e Configurações não oferece gerenciamento do catálogo de runtimes.

---

## 4. Arquitetura Proposta — ADR-007: Catálogo Declarativo + Adaptadores por Família

Para que novos runtimes e forks possam ser adicionados **sem refatorações invasivas**, o LL adotará um modelo em **dois níveis de extensibilidade**, espelhando a estratégia já comprovada de `locales/*.json`:

### Níveis de Extensibilidade

1. **Nível 1 — Extensão Sem Código (`runtimes-catalog/<id>.json`)**:
   - Cada runtime suportado é descrito por um arquivo JSON declarativo em `runtimes-catalog/` (diretório embutido no app + diretório sobrescrevível no workspace do usuário `<Workspace>/runtimes-catalog/`).
   - Forks comunitários que seguem a família `larp` (`larp-amd`, `larpcity/larp`, `VIda-LARP`, `Darner`, forks pessoais) passam a ser suportados **apenas adicionando um arquivo `.json`**, sem recompilar o LL.
2. **Nível 2 — Adaptador por Família (`IRuntimeAdapter`)**:
   - Diferenças comportamentais reais de CLI, geração de ambiente, detecção de layout ou cálculo de presets são encapsuladas em classes `sealed` pequenas em `LL.Core.Runtimes`, registradas explicitamente no `RuntimeAdapterRegistry` (sem reflection):
     - `LarpAmdRuntimeAdapter` (`adapterFamily: "larp-amd"`)
     - `LarpCityRuntimeAdapter` (`adapterFamily: "larpcity"`)
     - `GenericLarpRuntimeAdapter` (`adapterFamily: "generic-larp"`) — fallback padrão para novos forks JSON-only.

```mermaid
flowchart TD
    CatalogFiles["runtimes-catalog/*.json (Embutido + Workspace)"] --> Loader["IRuntimeCatalogLoader (LL.Infrastructure)"]
    Loader --> CatalogSvc["IRuntimeCatalogService (LL.Core)"]
    CatalogSvc --> Adapters["RuntimeAdapterRegistry (LarpAmd / LarpCity / Generic)"]
    Adapters --> Updater["LarpUpdateService (FULL vs UPDATE + Canais)"]
    Adapters --> Manager["LarpRuntimeManager (runtimes/<id>/<tag>/ + Deteccao)"]
    Adapters --> Runner["LarpProcessRunner (CLI + Env + cache/<id>/)"]
    Adapters --> Presets["SmartPresetEngine & CrashAdvisor"]
    CatalogSvc --> AppUi["LL.App (Updates, Play, Graphics, Wizard, Settings)"]
    Updater --> AppUi
    Manager --> AppUi
```

### Contrato do Manifesto Declarativo (`runtimes-catalog/<id>.json`)

Os dois manifestos abaixo são exatamente os arquivos embutidos em [`runtimes-catalog/`](../runtimes-catalog/) (validados por teste contra os nomes de asset reais das releases):

#### Exemplo A — `runtimes-catalog/larp-amd.json`
```json
{
  "schemaVersion": 1,
  "id": "larp-amd",
  "displayName": "larp-amd (iceboerg00)",
  "badgeShort": "larp-amd",
  "accentToken": "LlRuntimeLarpAmd",
  "adapterFamily": "larp-amd",
  "source": {
    "kind": "github",
    "owner": "iceboerg00",
    "repository": "larp-amd",
    "homepageUrl": "https://github.com/iceboerg00/larp-amd"
  },
  "channels": [
    {
      "id": "windows-amd",
      "labelKey": "runtime_channel.windows_amd",
      "os": ["Windows", "Linux"],
      "gpuVendors": ["Amd", "Nvidia", "Intel"],
      "fullAssetPattern": "^larp-amd.*\\.zip$",
      "updateAssetPattern": null,
      "checksumAssetNames": ["SHA256SUMS.txt", "SHA256SUMS"]
    }
  ],
  "packageLayout": {
    "executableRelativePaths": ["bin/larp.exe", "larp.exe"],
    "requiredDirectories": ["bin/shader-replace"],
    "metadataFilesAny": ["BUILD.txt", "options.ini"],
    "userOverrideFile": null,
    "isolatesCachePerRuntime": true
  },
  "detectionSignatures": {
    "priority": 50,
    "markerFilesAny": ["launcher.ini", "launch.ps1"],
    "buildTextRegex": "amd[- ]fix|larp-amd|tag\\s+amd-\\d",
    "tagRegexFromFolder": "(?:larp-)?amd(?:-fix)?-[0-9][a-z0-9.]*"
  },
  "changelogRules": {
    "impactScopeRegex": "shader\\s+recompile\\**\\s*:",
    "fullRegex": "recompile\\**\\s*:\\s*\\**\\s*yes",
    "noneRegex": "recompile\\**\\s*:\\s*\\**\\s*no\\b",
    "waveLanesResetRegex": "wave_lanes\\s*=\\s*32.*?back\\s+to\\s+[`\"']?(default|auto)[`\"']?"
  },
  "capabilities": {
    "supportsCardBudgetFlag": false,
    "supportsLangFlag": false,
    "supportsIncrementalUpdate": false,
    "supportsNvProfilePathCheck": false,
    "supportsUserEnvFile": false,
    "supportsLinuxNativeWrapper": false,
    "supportsDittoSrUpscaler": false,
    "supportsReflexModes": false,
    "supportsFrameGenMultiplier": false,
    "supportsDualSenseTouchpad": false,
    "supportsDualSenseHaptics": false
  },
  "extraOptions": []
}
```

#### Exemplo B — `runtimes-catalog/larpcity.json`
```json
{
  "schemaVersion": 1,
  "id": "larpcity",
  "displayName": "LarpCity",
  "badgeShort": "LarpCity",
  "accentToken": "LlRuntimeLarpCity",
  "adapterFamily": "larpcity",
  "source": {
    "kind": "forgejo",
    "baseUrl": "https://git.larpcity.xyz",
    "owner": "larpcity",
    "repository": "larp",
    "homepageUrl": "https://git.larpcity.xyz/larpcity/larp"
  },
  "channels": [
    {
      "id": "windows-nvidia",
      "labelKey": "runtime_channel.windows_nvidia",
      "os": ["Windows"],
      "gpuVendors": ["Nvidia"],
      "fullAssetPattern": "^larp-v.*-windows(?:-nvidia)?-FULL\\.zip$",
      "updateAssetPattern": "^larp-v.*-windows(?:-nvidia)?-UPDATE\\.zip$",
      "checksumAssetNames": ["SHA256SUMS.txt"],
      "tagExcludeRegex": "-(amd|arc|linux)"
    },
    {
      "id": "windows-amd",
      "labelKey": "runtime_channel.windows_amd",
      "os": ["Windows"],
      "gpuVendors": ["Amd"],
      "fullAssetPattern": "^larp-v.*-windows-amd-FULL\\.zip$",
      "updateAssetPattern": "^larp-v.*-windows-amd-UPDATE\\.zip$",
      "checksumAssetNames": ["SHA256SUMS.txt"],
      "tagIncludeRegex": "(^v\\d+\\.\\d+\\.\\d+$|-amd)"
    },
    {
      "id": "windows-arc",
      "labelKey": "runtime_channel.windows_arc",
      "os": ["Windows"],
      "gpuVendors": ["Intel"],
      "fullAssetPattern": "^larp-v.*-windows-arc-FULL\\.zip$",
      "updateAssetPattern": "^larp-v.*-windows-arc-UPDATE\\.zip$",
      "checksumAssetNames": ["SHA256SUMS.txt"],
      "tagIncludeRegex": "-arc"
    },
    {
      "id": "linux-proton",
      "labelKey": "runtime_channel.linux_proton",
      "os": ["Linux"],
      "gpuVendors": ["Amd", "Nvidia", "Intel"],
      "fullAssetPattern": "^larp-v.*-linux.*-FULL\\.zip$",
      "updateAssetPattern": "^larp-v.*-linux.*-UPDATE\\.zip$",
      "checksumAssetNames": ["SHA256SUMS.txt"],
      "tagIncludeRegex": "(^v\\d+\\.\\d+\\.\\d+$|-linux)"
    }
  ],
  "packageLayout": {
    "executableRelativePaths": ["bin/larp.exe", "larp.exe"],
    "requiredDirectories": ["bin/shader-replace"],
    "metadataFilesAny": ["BUILD.txt", "options.ini", "settings.ini"],
    "userOverrideFile": "user.env",
    "isolatesCachePerRuntime": true
  },
  "detectionSignatures": {
    "priority": 100,
    "markerFilesAny": ["FRAME-GENERATION.md", "user.example.ps1", "bin/streamline", "linux/run.sh"],
    "buildTextRegex": "LarpCity",
    "tagRegexFromFolder": "v\\d+\\.\\d+\\.\\d+(?:-(?:amd|arc|linux))?(?:-rc\\.\\d+)?"
  },
  "changelogRules": {
    "impactScopeRegex": "shader\\s+cache\\s+impact\\s*:",
    "impactSectionHeadingRegex": "^#{2,4}\\s*shader\\s+cache\\s+impact",
    "fullRegex": "\\bFULL\\b",
    "partialRegex": "\\bPARTIAL\\b|re-?translat|\\d[\\d,]*\\s+of\\s+\\d[\\d,]*\\s+programs|pipelines?\\s+(?:are\\s+)?rebuilt",
    "noneRegex": "\\bNONE\\b|touch(?:es)?\\s+no\\s+shader"
  },
  "capabilities": {
    "supportsCardBudgetFlag": true,
    "supportsLangFlag": true,
    "supportsIncrementalUpdate": true,
    "supportsNvProfilePathCheck": true,
    "supportsUserEnvFile": true,
    "supportsLinuxNativeWrapper": true,
    "supportsDittoSrUpscaler": true,
    "supportsReflexModes": true,
    "supportsFrameGenMultiplier": true,
    "supportsDualSenseTouchpad": true,
    "supportsDualSenseHaptics": true
  },
  "extraOptions": [
    { "key": "LARP_NO_TEARING", "type": "bool", "section": "graphics", "default": "0", "labelKey": "opt.no_tearing" },
    { "key": "LARP_CVV", "type": "bool", "section": "graphics", "default": "0", "gpuVendors": ["Nvidia"], "labelKey": "opt.nv_cvv" },
    { "key": "LARP_PACK_COPIES", "type": "bool", "section": "graphics", "default": "1", "gpuVendors": ["Amd"], "labelKey": "opt.pack_copies" },
    { "key": "LARP_WIN11", "type": "bool", "section": "advanced", "default": "1", "os": ["Linux"], "labelKey": "opt.proton_win11" }
  ]
}
```

---

## 5. Proposta Detalhada de Backend (`LL.Core` + `LL.Infrastructure`)

### 5.1 Novos Contratos e Modelos em `LL.Core/Runtimes/`

- **`RuntimeManifest`** (`record`): espelha o JSON do catálogo (`Id`, `DisplayName`, `BadgeShort`, `AccentToken`, `AdapterFamily`, `Source`, `Channels`, `PackageLayout`, `DetectionSignatures`, `ChangelogRules`, `Capabilities`, `ExtraOptions`, `IsBuiltIn`).
- **`RuntimeAdapterFamily`** (`enum`): `LarpAmd`, `LarpCity`, `GenericLarp`.
- **`ShaderCacheImpact`** (`enum`): `Unknown`, `None`, `Partial`, `Full`.
- **`RuntimeInstallMode`** (`enum`): `Full`, `IncrementalUpdate`.
- **`RuntimeManifestParser`** (`LL.Core`, sem I/O): converte o texto JSON em `RuntimeManifest` e valida tudo de uma vez (schema, ids seguros para pasta, nomes GitHub, regex compiláveis, caminhos relativos sem `..`, `extraOptions[].key` restrito a `LARP_*` para que um catálogo nunca altere `PATH` etc.). O campo opcional `unreadEnvironment` lista variáveis `LARP_*` das configurações do LL que o runtime não lê (conferidas no código-fonte da tag): o LL não as passa e esconde os campos que só as definem (`RuntimeManifest.Reads`); `LARP_DATA_DIR` / `LARP_CACHE_DIR` são recusadas. Toda regex de catálogo roda com `IgnoreCase`, `CultureInvariant` e timeout de 250 ms (`RuntimePatterns`).
- **`RuntimeCatalog`** (`LL.Core`, imutável): mescla embutido + `Workspace/runtimes-catalog/*.json` (mesmo `id` substitui, análogo a `locales/`), `DefaultRuntime`, `CompatibleChannels`/`RecommendChannel(manifest, hardware)` e `Detect(LocalPackageSnapshot)`.
- **`IRuntimeCatalogService`** (M2, `LL.Infrastructure/Runtimes/JsonRuntimeCatalogService.cs`): lê os arquivos do disco, entrega o texto ao parser, mantém o catálogo em cache e recarrega sob demanda. Um arquivo inválido, grande demais (> 256 KB) ou cujo nome não bate com o `id` vira um `RuntimeCatalogIssue` sem derrubar o catálogo.
- **`IRuntimeAdapter` & `RuntimeAdapterRegistry`** (registro explícito, fallback `GenericLarpRuntimeAdapter`):
  - `SelectAssets(manifest, channel, release, mode)` *(M1)* → exatamente um asset `FULL` ou `UPDATE` + arquivo de checksum (`SHA256SUMS.txt` do canal ou `<asset>.sha256`); zero ou vários candidatos é erro, nunca palpite. O adaptador `larp-amd` aceita o único `.zip` da release quando o nome antigo não bate com o padrão.
  - `AnalyzeChangelog(manifest, markdown)` *(M1)* → `ChangelogAnalysis` com `ShaderCacheImpact` e a frase original (`CacheImpactSummary`). Usa `RuntimeChangelogAnalyzer`, que **primeiro delimita o escopo** (linha `impactScopeRegex`, senão a primeira linha sob o título `impactSectionHeadingRegex`) e só então testa `fullRegex` → `partialRegex` → `noneRegex`, evitando falsos positivos como *"which is a FULL cache impact, so it waits…"*.
  - `BuildInvocationPlan(...)`, `RecommendProfile(...)` e `AnalyzeCrash(...)` *(M3)*: entram no contrato quando houver o comportamento de execução que os usa.

### 5.2 Evolução Retrocompatível dos Modelos Existentes (`LL.Core`)

- **`LocalLarpInstallation`** (`src/LL.Core/Updates/LocalLarpInstallation.cs`):
  - Adicionar propriedades com defaults seguros: `string RuntimeId = "larp-amd"`, `string? ChannelId = null`, `RuntimeInstallMode InstallMode = RuntimeInstallMode.Full`.
- **`LarpReleaseInfo` e `ChangelogAnalysis`** (`src/LL.Core/Updates/ReleaseModels.cs`):
  - `LarpReleaseInfo`: adicionar `string RuntimeId = "larp-amd"`, `IReadOnlyList<string> MatchedChannelIds` (opcional).
  - `ChangelogAnalysis`: manter `RequiresShaderRecompile` (derivado como `CacheImpact is ShaderCacheImpact.Partial or ShaderCacheImpact.Full`) para 100% compatibilidade com testes existentes, adicionando `ShaderCacheImpact CacheImpact` e `string? CacheImpactSummary`.
- **`LaunchProfile`** (`src/LL.Core/Configuration/ConfigurationModels.cs`):
  - *(M3 — adicionados junto com o mapeamento que os consome)* Expandir `UpscalerMode` com `DittoSr` (suportado pelo LarpCity, oculto quando `Capabilities.SupportsDittoSrUpscaler == false`).
  - Expandir `LowLatencyMode` / `ReflexMode`, adicionar campos opcionais compatíveis: `int? CardBudgetMb`, `string? Resolution`, `string? UpscalerScale`, `int FrameGenMultiplier = 2`, `bool DualSenseTouchpad = true`, `bool DualSenseHaptics = true`, `string DualSenseTriggerStrength = "strong"`, e `IReadOnlyDictionary<string, string> ExtraEnvironmentOptions` para chaves dinâmicas de `extraOptions[]`.
- **`UserSettings`** (`src/LL.Core/Configuration/UserSettings.cs`):
  - Adicionar `string PreferredRuntimeId = "larp-amd"`, `IReadOnlyDictionary<string, string> PreferredChannelByRuntime`, `IReadOnlyDictionary<string, bool> IncludePrereleasesByRuntime` e `IReadOnlyDictionary<string, LaunchProfile> ProfilesByRuntime` (fallback para `Profile` legado).

### 5.3 Layout de Workspace & Isolamento de Caches (`LL.Infrastructure`)

Alteração crítica em `WorkspacePaths.cs` e `LarpProcessRunner.cs` para impedir corrupção/recompilação cruzada de shaders:

```text
<LL_Workspace>/
├── runtimes-catalog/                  # Novos runtimes JSON adicionados pelo usuário (sem recompilar)
├── runtimes/
│   ├── larp/                          # Legado (lido automaticamente como runtimeId = "larp-amd")
│   ├── larp-amd/<tag>/                # Instalações gerenciadas do iceboerg00/larp-amd
│   └── larpcity/<channel>/<tag>/      # Instalações gerenciadas do larpcity/larp
├── cache/
│   ├── larp-amd/                      # Cache isolado para larp-amd (fallback para data/cache legado se existir)
│   └── larpcity/                      # Cache isolado para LarpCity (shaders/ + pipelines/)
├── data/                              # Saves compartilhados (data/<TitleId>/saves/) preservados entre runtimes
│   ├── options.ini
│   └── settings.ini
└── logs/
```

- **Regra de ouro**: **`data/` (saves)** permanece compartilhado/preservado ao alternar de runtime ou instalar builds, enquanto **`cache/<runtimeId>/` (`LARP_CACHE_DIR`)** fica isolado por runtime. `ZipSaveBackupService` continua funcionando sem alterações estruturais.
- Para LarpCity no Windows, sempre definir `LARP_PIPELINE_CACHE_DIR` apenas se configurado pelo usuário, mantendo o padrão por `<adapter>-<driver>` dentro de `cache/larpcity/`.

### 5.4 Atualizador Multi-Canal e Incremental (`LarpUpdateService.cs` & `LarpRuntimeManager.cs`)

1. **Novas assinaturas de serviço** (ou sobrecargas compatíveis em `ILarpUpdateService`):
   - `FetchReleasesAsync(RuntimeManifest runtime, bool includePrereleases, CancellationToken)`
   - `InstallReleaseAsync(RuntimeManifest runtime, RuntimeChannelSpec channel, LarpReleaseInfo release, RuntimeInstallMode mode, string? baseInstallationIdToUpdate, IProgress<double>? progress, CancellationToken)`
2. **Seleção de asset e verificação SHA-256**:
   - Usar `fullAssetPattern` / `updateAssetPattern` do `RuntimeChannelSpec` escolhido (ou selecionado automaticamente a partir do `HardwareProfile` do usuário).
   - Estender `ResolveExpectedSha256Async` para aceitar `SHA256SUMS.txt` (além de `SHA256SUMS`, `<asset>.sha256` e tabela inline Markdown do release body).
3. **Fluxo `FULL` vs `UPDATE`**:
   - **`Full`**: extrai com proteção Zip-Slip para `runtimes/<runtimeId>/<channel>-<tag>/` (ou `runtimes/<runtimeId>/<tag>/`), grava `ll-runtime.json` com metadados (`runtimeId`, `channelId`, `tag`, `installedAtUtc`) e ativa a instalação.
   - **`IncrementalUpdate`** (ex.: `larp-v1.3.1-rc.1-windows-UPDATE.zip` do LarpCity): exige uma instalação base compatível (`baseInstallationIdToUpdate` do mesmo `RuntimeId` e `ChannelId`); copia a instalação base para a nova pasta versionada (ou atualiza in-place quando for pasta externa local com confirmação explícita do usuário), **preserva `user.ps1`, `user.env`, `data/`, `cache/`, `mods/`, `mfg/`, `bin/streamline/`** e aplica apenas os arquivos do `UPDATE.zip` por cima com Zip-Slip guard.
4. **Detecção automática na importação local (`RegisterExternalInstallationAsync`)**:
   - Inspeciona `ll-runtime.json` → `detectionSignatures.buildTextRegex` em `BUILD.txt` → `markerFilesAny` (`FRAME-GENERATION.md`, `bin/streamline`, `linux/run.sh`, `launcher.ini`) ordenados por `priority`.
   - Grava `RuntimeId` e `ChannelId` inferidos em `external-runtimes.json` (permitindo ajuste manual caso dois forks tenham árvore idêntica).

### 5.5 Execução Adaptada por Família (`LarpProcessRunner.cs`)

- **Desacoplamento de CLI e ambiente**: `LarpProcessRunner` resolve `RuntimeManifest` + `IRuntimeAdapter` da instalação ativa antes de montar o `ProcessStartSpec`:
  - **`LarpAmdRuntimeAdapter`**: mantém 100% da paridade atual com `launch.ps1` via `LarpOptionsEnvironmentMapper` (`run "<exe>" --execute`, `LARP_DLSS_PATH`, `LARP_FSR_PATH`, `bin/xess`, `shader-replace-none`).
  - **`LarpCityRuntimeAdapter`**:
    - CLI suporta `--card-budget <MB>` (quando definido) e `--lang <TAG>` (sincronizado com `LocaleCode` do LL se desejado).
    - Sincroniza apenas chaves configuradas pelo LL em `options.ini` / `user.env` (sem gravar chaves obsoletas que gerem warnings como `wave_lanes` se não alteradas; preserva integralmente `user.ps1` criado manualmente pelo usuário sem jamais sobrescrevê-lo ou executá-lo via `iex`).
    - Detecta automaticamente `bin/streamline/` e `mfg/` locais (BYOF) antes de habilitar `LARP_MFG_UNLOCKER` / `LARP_FG_BACKEND=streamline`, evitando erro `0xBAD00001` por DLLs ausentes.
    - No **Linux**, se existir `linux/run.sh` e `Capabilities.SupportsLinuxNativeWrapper == true` (quando o usuário optar por wrapper nativo do pacote em vez de caminho customizado), pode apontar o comando para o wrapper respeitando `PROTONPATH` e `LARP_WIN11`, mantendo total compatibilidade com `LarpRunnerOptions.CompatibilityWrapperPath`.
- **`SmartPresetEngine` & `CrashAdvisor`**:
  - `SmartPresetEngine` considera o `RuntimeManifest`: por exemplo, no LarpCity com NVIDIA sugere canal `windows-nvidia`, `UpscalerMode.Dlss`, `ReflexMode.On`, e só recomenda `FrameGeneration` compatível com as capabilities do canal; em GPU ≤ 8 GB no LarpCity pode sugerir `--stream-budget` / `--card-budget` seguros sem regressão no `larp-amd`.
  - `CrashAdvisor` reconhece saídas específicas documentadas pelo `larpcity/larp`: ex. `0xBAD00001` / `0xBAD00004` (Streamline/OptiScaler vs `LARP_MFG_UNLOCKER`), `FidelityFX 6` no Linux sem `LARP_WIN11=1`, erro de heap NVIDIA `0x887A0005` recomendando `larp.exe nv-profile --mb 2048` específico para o caminho do executável ativo.

---

## 6. Proposta Detalhada de Frontend & UX (`LL.App`)

Todas as evoluções visuais preservam o estilo **PortWatch VI**, o layout SPA atual, `Tokens.axaml` e os catálogos `locales/pt-BR.json` + `locales/en-US.json`:

### 6.1 Novos Tokens Semânticos (`src/LL.App/Styles/Tokens.axaml`)

Adicionar tokens no `Dark` e `Light` `ThemeDictionary` (sem hex em Views `.axaml`):
- **Badges de Runtime**:
  - `LlRuntimeLarpAmdBgBrush` / `BorderBrush` / `FgBrush` (tom rubi/AMD consistente com vendor AMD existente)
  - `LlRuntimeLarpCityBgBrush` / `BorderBrush` / `FgBrush` (tom violeta-carmesim/íris da identidade PortWatch)
  - `LlRuntimeCustomBgBrush` / `BorderBrush` / `FgBrush` (neutro elevado para forks comunitários via JSON)
- **Badges Tri-Estado de Shader Cache** (reaproveitando paletas Success / Warning / Error):
  - `NONE`: verde (`LlSuccess*`) — *"Sem recompilação de shaders"*
  - `PARTIAL`: âmbar (`LlWarning*`) — *"Recompilação parcial (ex.: 711 de 1.110 programas)"*
  - `FULL`: vermelho/destaque (`LlError*`) — *"Recompilação completa de shaders na primeira execução"*

### 6.2 Mudanças por Tela & ViewModel

1. **Atualizações (`UpdatesView` / `UpdatesViewModel`)**:
   - **Cabeçalho Seletor Duplo**:
     - `ComboBox` **Runtime** (`larp-amd (iceboerg00)`, `LarpCity`, + quaisquer runtimes adicionados em `runtimes-catalog/`).
     - `ComboBox` **Canal** preenchido pelos canais do runtime selecionado, com opção **`Automático (Recomendado p/ Hardware)`** no topo que pré-seleciona o canal compatível com OS + GPU (`windows-nvidia`, `windows-amd`, `windows-arc`, `linux-proton`).
     - `CheckBox` **"Incluir versões de teste (RC / Pre-release)"** — essencial porque LarpCity publica RCs frequentes como `v1.3.1-rc.1`.
   - **Seletor de Modo de Instalação (`FULL` vs `UPDATE`)**:
     - Quando a release escolhida oferece `UPDATE.zip` **e** já existe uma instalação compatível do mesmo `RuntimeId`/`ChannelId`, exibir radio/toggle claro: *"Atualização rápida (`UPDATE`, ~17 MB, mantém base)"* vs *"Instalação completa (`FULL`, ~133 MB)"*. Caso não exista base compatível, travar em `FULL` com explicação objetiva.
   - **Changelog & Alertas**:
     - Substituir o banner booleano único por um card de impacto tri-estado (`NONE` / `PARTIAL` / `FULL`) exibindo a frase extraída do release notes, além do asset exato que será baixado e status SHA-256 (`SHA256SUMS.txt`).
   - **Rollback / Versões Instaladas**:
     - Exibir badges `[LarpCity · windows-nvidia]` / `[larp-amd]` ao lado de cada tag instalada e permitir ativar qualquer runtime instalado com 1 clique.

2. **Jogar (`PlayView` / `PlayViewModel`)**:
   - **Seletor de Instalação Ativa**:
     - Cada item do `ComboBox` exibe além do badge de origem (`Baixada pelo LL` / `Pasta local`), uma pill compacta do **Runtime** (`LarpCity` / `larp-amd`) e **Canal** (`NVIDIA` / `AMD` / `Linux`).
     - Na importação de pasta local (`Procurar pasta existente...`), detectar automaticamente o runtime e exibir um feedback claro: *"Pasta detectada como LarpCity (windows-nvidia)"* com opção rápida de ajustar caso o usuário queira outro perfil.
   - **Banner Inteligente de Compatibilidade Hardware × Runtime**:
     - Se uma GPU NVIDIA estiver com build exclusivo AMD ativo (ou GPU Intel Arc / AMD com build incompatível), exibir um banner `ll-banner-warn` na Home com botão direto *"Ir para Atualizações e baixar canal compatível"*.
   - **Feed de Releases & Notificações**:
     - Mostrar o runtime ao qual as novidades se referem e filtrar alertas de atualização pelo `RuntimeId` + `ChannelId` ativos (permitindo alternar para "Todos os runtimes" no card de Releases).

3. **Gráficos (`GraphicsView` / `GraphicsViewModel`) e Controles (`ControlsView` / `ControlsViewModel`)**:
   - **Faixa de Contexto no Topo**: pill informativa indicando *"Editando perfil para: LarpCity (`windows-nvidia`) · `cache/larpcity` isolado"*.
   - **Capability Gating Reativo**:
     - Ex.: opção de upscaler `DittoSR`, multiplicador `2x..6x` de Frame Gen, campo `Card Budget (MB)` (`--card-budget`), toggles avançados DualSense (`LARP_DS_TOUCHPAD`, `LARP_DS_HAPTICS`, `LARP_DS_TRIGGER_STRENGTH`) aparecem somente quando `ActiveCapabilities` do runtime suporta; opções específicas de AMD (`AmdLeaveOut`, `AmdGlassPrepass`) são ocultadas ou sinalizadas como exclusivas quando incompatíveis.
   - **Seção Expansível "Opções Específicas do Runtime (Manifesto)"**:
     - Renderiza dinamicamente `ExtraOptions` vindas do arquivo JSON do runtime (`bool` → `CheckBox`, `enum` → `ComboBox`, `int`/`string` → `TextBox`), respeitando filtro `gpuVendors`/`os` do manifesto. Isso garante que um novo fork adicionado via JSON possa expor suas próprias flags `LARP_*` na UI **sem alterar C# ou AXAML**.

4. **Assistente de Configuração Inicial (`FirstRunWizardView` / `FirstRunWizardViewModel`)**:
   - Na **Etapa 2 (Versão do larp)**: permitir escolher o runtime recomendado (destacando a combinação ideal detectada: ex. *NVIDIA no Windows → LarpCity (`windows-nvidia`)*; *AMD no Windows → opção destacada entre LarpCity (`windows-amd`) e `larp-amd`*; *Linux → LarpCity (`linux-proton`)*), mostrando apenas as versões já compatíveis com o sistema do usuário.

5. **Configurações (`SettingsView` / `SettingsViewModel`)**:
   - Novo card colapsável **"Catálogo de Runtimes"**:
     - Lista todos os runtimes descobertos (embutidos + `Workspace/runtimes-catalog/*.json`), mostrando origem, repositório GitHub e adaptador (`larp-amd`, `larpcity`, `generic-larp`).
     - Botões **"Abrir pasta de catálogos"** e **"Recarregar catálogos"** (idêntico ao fluxo de `locales/`).
     - Modal enxuta **"Adicionar fork do GitHub"** que cria um `<id>.json` válido na pasta `runtimes-catalog/` do usuário usando `adapterFamily: "generic-larp"`.

6. **Diagnóstico (`DiagnosticsView` / `DiagnosticsViewModel`)**:
   - Ações rápidas condicionadas ao runtime e GPU: botão **"Verificar NVIDIA Shader Heap (`nv-profile`)"** (exibindo status sem UAC e oferecendo aplicar `--mb 2048`/`1024` via elevação explícita quando NVIDIA + `SupportsNvProfilePathCheck`), além de informar no bundle de logs (`zip-logs`) qual `RuntimeId`, `ChannelId` e pasta de cache foram usados.

### 6.3 Internacionalização: Catálogo `en-US` Completo

Hoje só `locales/pt-BR.json` é embarcado; `docs/LOCALIZATION.md` já prevê `en-US` como fallback secundário. Esta evolução adiciona o inglês como segundo idioma oficial:

- **`locales/en-US.json`** com `code: "en-US"`, `nativeName: "English (United States)"` e **100% das chaves** do `pt-BR.json` (incluindo as novas chaves multi-runtime de M4: `runtime_channel.*`, `opt.*`, badges de cache tri-estado, catálogo de runtimes). Placeholders `{nome}` idênticos aos do `pt-BR`.
- **Seleção**: aparece automaticamente no seletor de idioma de Configurações (descoberta já existente via `JsonLocaleLoader`); o padrão continua `pt-BR`, e a escolha persiste em `UserSettings.LocaleCode`.
- **Wizard e runtimes**: quando `LarpCityRuntimeAdapter` suportar `--lang <TAG>` (`Capabilities.SupportsLangFlag`), o LL pode repassar o idioma ativo (`pt-BR` / `en-US`) ao `larp.exe`.
- **Governança (teste obrigatório)**: um teste em `LL.Tests` falha se `en-US.json` não tiver exatamente o mesmo conjunto de chaves do `pt-BR.json`, se algum valor estiver vazio ou se os placeholders `{...}` divergirem entre os dois idiomas. A partir de M1.5, **toda nova chave entra nos dois arquivos no mesmo commit**.
- **Layout**: as telas já usam `MinWidth` em vez de `Width` fixo para botões; capturas headless em `en-US` (M5) verificam que nenhum texto em inglês é cortado.

---

## 7. Migração, Retrocompatibilidade e Segurança (BYOF)

- **Migração silenciosa de instalações existentes (`v0.x` → multi-runtime)**:
  - Pastas já instaladas em `runtimes/larp/<tag>/` continuam sendo lidas e mapeadas virtualmente como `RuntimeId = "larp-amd"` sem mover nem apagar arquivos do usuário.
  - Cache legado em `<Workspace>/data/cache` continua utilizável para instalações legadas de `larp-amd` até que o usuário instale/execute novos runtimes que usarão `cache/<runtimeId>/`.
  - Entradas em `external-runtimes.json` sem `runtimeId` recebem detecção automática na leitura.
  - `UserSettings` antigo sem `ProfilesByRuntime` migra seu `Profile` único como perfil padrão do `larp-amd`.
- **Limites Legais e de Segurança Reforçados**:
  - **BYOF e SDKs de Terceiros**: embora o LarpCity documente Streamline (`bin/streamline/`) e MFG Unlocker / OptiScaler (`mfg/`), o LL **nunca baixa nem embute** DLLs proprietárias ou arquivos do jogo — apenas detecta presença local e habilita as variáveis correspondentes quando presentes.
  - **Zero execução de scripts externos**: `user.ps1` do usuário jamais é executado como script arbitrário nem sobrescrito pelo LL; o LL usa `user.env` (pares chave-valor simples) ou variáveis de processo diretas no `ProcessStartInfo`.
  - **Zip-Slip & SHA-256**: tanto `FULL.zip` quanto `UPDATE.zip` passam pelo mesmo pipeline seguro de staging + verificação contra `SHA256SUMS.txt` + extração validada antes de tocar a árvore versionada.

---

## 8. Roadmap de Implementação Faseado e Plano de Testes

| Fase | Escopo | Entregáveis Principais | Critério de Verificação / Testes |
|---|---|---|---|
| **M1 — Catálogo & Domínio (`LL.Core`)** | Contratos, catálogo JSON e modelos multi-runtime | `RuntimeManifest`, `IRuntimeCatalogService`, `IRuntimeAdapter`, `RuntimeAdapterRegistry`, `ShaderCacheImpact`, evolução retrocompatível de `LocalLarpInstallation`, `LaunchProfile`, `UserSettings`, `ChangelogAnalysis`, `SmartPresetEngine` e `CrashAdvisor`. | Testes unitários de parsing de JSON válido/inválido, fallback workspace override, seleção de canal por OS/GPU e análise de changelog `NONE`/`PARTIAL`/`FULL` (>90% cobertura em `LL.Core.Runtimes`). |
| **M1.5 — Idioma Inglês (`en-US`)** | Segundo idioma oficial | `locales/en-US.json` com 100% das chaves atuais, `LOCALIZATION.md` atualizado e teste de paridade `pt-BR` ↔ `en-US` (chaves, valores não vazios e placeholders). | Teste de paridade verde; seletor de idioma lista *Português - Brasil* e *English (United States)*; capturas headless da Home/Wizard em `en-US` sem `[missing:` nem texto cortado. |
| **M2 — Armazenamento, Cache & Updater (`LL.Infrastructure`)** | Catálogo em disco, cache isolado e downloads `FULL`/`UPDATE` | `JsonRuntimeCatalogService`, `WorkspacePaths` (`runtimes/<id>/`, `cache/<id>/`, fallback legado `runtimes/larp/`), suporte `SHA256SUMS.txt`, fluxo `FULL` + `UPDATE` em `LarpUpdateService`, detecção em `LarpRuntimeManager`. | Testes com ZIPs sintéticos e `IGitHubReleaseClient` mockado garantindo: proteção Zip-Slip, preservação de `data/` e `user.ps1` em `UPDATE`, isolamento de `cache/<id>/` e leitura legada `runtimes/larp/`. |
| **M3 — Adaptadores de Execução & Config (`Core` + `Infra`)** | Paridade `larp-amd` + suporte completo `larpcity/larp` | `LarpAmdRuntimeAdapter`, `LarpCityRuntimeAdapter`, `GenericLarpRuntimeAdapter`, integração em `LarpProcessRunner` (incluindo `--card-budget`, `--lang`, `user.env`, detecção Streamline local e Linux `run.sh`). | Testes de snapshot de `LarpInvocationPlan` e `ProcessStartSpec` para `larp-amd`, `larpcity` Windows (NVIDIA/AMD/Arc) e `larpcity` Linux/Proton. |
| **M4 — Frontend Multi-Runtime (`LL.App`)** | UX multi-runtime, tokens, i18n e formulários dinâmicos | Novos tokens em `Tokens.axaml`, chaves em `locales/pt-BR.json` **e** `locales/en-US.json`, atualização de `UpdatesView`, `PlayView`, `GraphicsView`, `ControlsView`, `FirstRunWizardView`, `DiagnosticsView` e card de catálogo em `SettingsView`. | Testes de ViewModels (`AppViewModelsAndGovernanceTests`) + validação de governança (zero hex hardcoded em `.axaml`, 100% chaves `Tr` em `pt-BR.json` e paridade com `en-US.json`). |
| **M5 — Validação Visual, CI & Doc-Sync** | Polimento visual Escuro/Claro e documentação final | Capturas headless (`HeadlessUiRenderTests`) de Updates/Play/Settings multi-runtime em `pt-BR` e `en-US`, atualização de [`LARP_INTEGRATION.md`](LARP_INTEGRATION.md), [`ARCHITECTURE.md`](ARCHITECTURE.md), [`DESIGN_SYSTEM.md`](DESIGN_SYSTEM.md) e build verde nos 3 SOs. | `dotnet build LL.slnx -c Release -warnaserror`, `dotnet test LL.slnx -c Release --no-build` e pipeline CI (`.github/workflows/ci.yml`) 100% verde (`windows-latest`, `macos-latest`, `ubuntu-latest`). |

---

## 9. Status de Execução

### M1 — Catálogo & Domínio (`LL.Core`) · **Concluída**
- [x] `RuntimeManifest` e tipos (`RuntimeChannelSpec`, `RuntimePackageLayout`, `RuntimeDetectionSignatures`, `RuntimeChangelogRules`, `RuntimeCapabilities`, `RuntimeExtraOption`), enums `RuntimeAdapterFamily`, `ShaderCacheImpact`, `RuntimeInstallMode`.
- [x] `RuntimeManifestParser` com validação completa e `RuntimePatterns` (regex com timeout).
- [x] `RuntimeCatalog`: mesclagem embutido + usuário, canal recomendado por OS/GPU, detecção de pasta local (`ll-runtime.json` → `BUILD.txt` → marcadores por prioridade → fallback `larp-amd`) com inferência de canal e tag.
- [x] `IRuntimeAdapter` + `RuntimeAdapterRegistry` + adaptadores `LarpAmd` / `LarpCity` / `GenericLarp` (seleção `FULL`/`UPDATE` e changelog).
- [x] `RuntimeReleaseMatcher`: filtro de releases por canal (tags incluídas/excluídas, RCs opcionais) e seleção de checksum.
- [x] `ChangelogAnalysis` tri-estado com `RequiresShaderRecompile` derivado; `ChangelogParser` passa a reconhecer também `Shader recompile: no`.
- [x] Retrocompatibilidade: `LocalLarpInstallation` (`RuntimeId`/`ChannelId`/`InstallMode`), `LarpReleaseInfo.RuntimeId`, `UserSettings` (`PreferredRuntimeId`, canais, RCs e perfis por runtime, `ResolveProfile`/`WithProfile`); `LauncherStateStore` agora salva a partir das configurações lidas, sem descartar campos que não edita.
- [x] Manifestos embutidos `runtimes-catalog/larp-amd.json` e `larpcity.json`, copiados para a saída do app.
- [x] Testes: 52 novos (parser, catálogo, matcher com os assets reais de `v1.3.0` e RCs `v1.3.1-*`, changelog com trechos reais, migração de settings). Cobertura de linhas de `LL.Core.Runtimes`: **≈92%**. `dotnet build -c Release -warnaserror` limpo.

**Ajustes em relação ao plano original**
- `IRuntimeCatalogService` e `IRuntimeCatalogLoader` foram para M2 (dependem de I/O); em M1 o núcleo puro é `RuntimeCatalog`.
- Campos novos de `LaunchProfile`, `RecommendProfile`/`AnalyzeCrash` por runtime e `BuildInvocationPlan` no adaptador foram para M3, onde passam a ter uso real.
- `changelogRules` ganhou um esquema único (`impactScopeRegex`, `impactSectionHeadingRegex`, `fullRegex`, `partialRegex`, `noneRegex`, `waveLanesResetRegex`) após conferir as notas reais.
- `larp-amd` declara `os: ["Windows", "Linux"]` (as notas da 4.6.1 cobrem Proton) e detecção por `tag amd-*` no `BUILD.txt`.

**Achados para M2**: a release estável `v1.3.0` do LarpCity não publica `SHA256SUMS.txt` (só a tabela no corpo); o leitor de checksum precisa da tabela inline. Releases do `larp-amd` também publicam um `larp.exe` solto, ignorado pela seleção.

### M1.5 — Idioma Inglês (`en-US`) · **Concluída**
- [x] `locales/en-US.json` com as 309 chaves do `pt-BR` (`nativeName` *English (United States)*), copiado para a saída do app e listado no seletor de idioma.
- [x] `LocaleCatalogParityTests`: mesmas chaves nos dois arquivos, nenhum valor vazio, mesmos `{placeholders}` por chave e `_meta` válido (conferido que falha ao remover uma chave ou trocar um placeholder).
- [x] Teste headless troca para `en-US` e captura as 6 seções e o assistente (`v10_en_*.png`), com cobertura de 100%.
- [x] Corrigido o que as capturas revelaram (afetava os dois idiomas): rótulos de `CheckBox` escondiam `_` (`LARP_HDR` → `LARPHDR`), agora são `TextBlock` com guarda em teste; o status da tela de Atualizações não era retraduzido na troca de idioma, agora guarda chave + argumentos.
- O repasse de `--lang` ao `larp.exe` depende de `BuildInvocationPlan` e fica com a **M3**.

**Pendências de i18n já existentes, para a M4**: os valores dos `ComboBox` de Gráficos/Controles/Diagnóstico mostram o nome do enum (`SeriesX`, `Fsr`, `Menu`) em qualquer idioma; precisam de chaves de rótulo, que a M4 já cria para as opções por runtime. *(Resolvido na M4: chaves `enum.*`.)*

### M2 — Armazenamento, Cache & Updater (`LL.Infrastructure`) · **Concluída**
- [x] `IRuntimeCatalogService` / `JsonRuntimeCatalogService`: embutido + `<Workspace>/runtimes-catalog/`, cache, `ReloadAsync`, problemas por arquivo em `RuntimeCatalogIssue`. Registrado no DI.
- [x] `WorkspacePaths`: `runtimes/<id>/[<canal>/]<tag>/` (canal só para runtimes com mais de um), `runtimes/larp/` legado intacto, `cache/<id>/` com `data/cache` mantido para o `larp-amd` enquanto existir, pastas do catálogo. Ids validados segmento a segmento (`ManagedInstallationIds`): nada sai de `runtimes/` nem aponta para `runtimes/larp/`; o id `larp` passou a ser reservado no parser.
- [x] Checksums (`ReleaseChecksums`, Core): `SHA256SUMS[.txt]`, `<asset>.sha256` e tabelas das notas nas duas ordens (nome→HASH maiúsculo do LarpCity). O `GitHubReleaseClient` agora lê o `digest` que o GitHub publica para **todo** asset, o que também passa a valer para o fluxo legado.
- [x] `InstallReleaseAsync(RuntimeInstallRequest)`: SHA-256 **obrigatório**, resolvido antes do download e conferido entre todas as fontes (`runtime.checksum_missing` / `runtime.checksum_conflict`); FULL com `ll-runtime.json`; UPDATE sobre base gerenciada gera nova pasta versionada (a base fica para rollback); UPDATE sobre pasta local só in-place com consentimento explícito e rollback automático em falha; `RuntimeUpdatePolicy` preserva `data/`, `cache/`, `mods/`, `mfg/`, `bin/streamline/`, `user.ps1`, `user.env` e o `userOverrideFile`.
- [x] `LarpRuntimeManager`: lista o layout legado e o novo (pelo `ll-runtime.json`), ativa/exclui por id novo (removendo pastas de canal/runtime vazias), detecta runtime e canal ao importar pasta local, grava-os em `external-runtimes.json` (registros antigos são detectados ao listar) e valida a pasta pelo `packageLayout` do runtime detectado.
- [x] `LarpProcessRunner`: instalações gerenciadas usam `cache/<runtime>/` como `LARP_CACHE_DIR`.
- [x] Testes: 52 novos (257 no total) com ZIPs sintéticos no formato real (`Larp/` no LarpCity) e `IGitHubReleaseClient` simulado: Zip-Slip, preservação em UPDATE, rollback in-place, isolamento de cache, leitura legada de `runtimes/larp/` e de `external-runtimes.json` antigo, ids maliciosos. `dotnet build -c Release -warnaserror` limpo.

**Ajustes em relação ao plano original**
- Loader e serviço viraram uma classe só (`JsonRuntimeCatalogService`): ler, validar e manter o catálogo não justificavam duas abstrações.
- O fluxo novo **exige** checksum, que o plano tratava como opcional. Isso é viável porque o GitHub publica digest para todo asset (verificado nas releases reais do `larp-amd` e do LarpCity). O fluxo legado continua verificando só quando há digest, mas agora quase sempre há.
- Assinatura: `InstallReleaseAsync(RuntimeInstallRequest, progress, ct)` em vez da lista longa de parâmetros; o pedido inclui `AllowInPlaceUpdate` para o consentimento da atualização in-place.
- A interface ainda usa os métodos legados (`runtimes/larp/<tag>/`); a troca para o fluxo por runtime é da M4. Nada muda para o usuário até lá.

**Achados para M3/M4**
- As notas do LarpCity dizem que no Windows os saves ficam em `data\` **dentro** do pacote e que o UPDATE substitui `bin\launch.ps1`. Para instalações gerenciadas o LL aponta `LARP_DATA_DIR` para o `data/` do workspace; a M3 precisa confirmar que o LarpCity respeita `LARP_DATA_DIR` como o `larp` original.
- Uma pasta local chamada só `Larp` (nome do zip do LarpCity) não revela o canal (`ChannelId` nulo); a M4 deve deixar o usuário escolher.
- O cabeçalho mostra o id da instalação ativa; com ids novos (`larpcity/windows-amd/v1.3.0`), a M4 deve exibir nome do runtime + tag.

### M3 — Adaptadores de Execução & Config (`Core` + `Infra`) · **Concluída**
Baseada na documentação oficial do LarpCity (`docs/environment-variables.md`, `docs/launchers/*.bat`, `docs/troubleshooting-and-crashes.md`, `docs/setup-and-quickstart.md`).
- [x] `IRuntimeAdapter` ganhou `BuildInvocationPlan`, `RecommendProfile` e `AnalyzeCrash`. `larp-amd` (e forks genéricos) usam o `LarpConfigMapper` sem mudança, com teste de paridade exata; LarpCity usa `RuntimeLaunchPlanner.BuildLarpCity`.
- [x] **Achado central**: no LarpCity toda `LARP_*` sobrepõe o menu F10 (`settings.ini`). O plano do LarpCity define só `LARP_DISPLAY_MODE` (como os launchers dele) e o que o usuário mudou em relação ao padrão; os padrões do `larp-amd` (`LARP_DS_TRIGGERS=1`, `LARP_DS_LIGHTBAR=off`, `LARP_MFG_UNLOCKER=0`, `LARP_EXPOSURE=0`...) não são repassados. No `options.ini` grava apenas `stream_budget`.
- [x] `LaunchProfile`: `UpscalerMode.DittoSr` e `UpscalerMode.Auto` (novo padrão; o `larp-amd` não usa o upscaler), `ReflexMode`, `CardBudgetMb`, `Resolution`, `UpscalerScale`, `FrameGenMultiplier`, `Reflex`, `DualSenseTouchpad`, `DualSenseHaptics`, `DualSenseTriggerStrength`, `RuntimeLanguage` (`"launcher"` segue o idioma do LL) e `ExtraEnvironmentOptions`. Os campos novos são anuláveis/opcionais: nulo = o runtime decide.
- [x] Capacidades: `--card-budget` antes do `--`, `--lang` antes de `run` (mapeando `pt-BR`/`en-US` para as 11 línguas do LarpCity), `extraOptions` do manifesto (só chaves declaradas, valores tipados, filtradas por SO e GPU). Valores inválidos param o lançamento com código `config.invalid_*`.
- [x] `user.env` (`supportsUserEnvFile`): lido pelo runner, só `LARP_*`, nunca `LARP_DATA_DIR`/`LARP_CACHE_DIR`, até 64 KB. Precedência: perfil → `options.ini` → `user.env` → pastas do LL. Linhas ignoradas aparecem na saída do Jogar.
- [x] Runner: localiza o título pelo argumento depois de `run` (`LarpConfigMapper.FindTitleExecutable`), já que `--lang` vem antes.
- [x] `LarpCityGuidance`: preset pela tabela de VRAM do LarpCity (Series X só a partir de 16 GB, DLSS em RTX senão FSR, Reflex em NVIDIA, light bar seguindo o jogo) e diagnóstico pelos códigos de saída do guia dele (`nv-profile`, `no host copy`, `amdxc64.dll`, `crashes.log`, código 78 sem ray tracing). Chaves `crash.larpcity_*` em pt-BR e en-US.
- [x] App: Jogar monta o plano, a prévia da linha de comando, o preset recomendado e o diagnóstico pelo adaptador do runtime da instalação ativa (`LauncherStateStore.ResolveActiveRuntime`). O diagnóstico agora também recebe a última linha de erro do log.
- [x] Testes: 44 novos (301 no total), com snapshots de `LarpInvocationPlan` para `larp-amd` e LarpCity (Windows NVIDIA/AMD/Arc e Linux/Proton) e de `ProcessStartSpec` (`user.env`, `--lang`). Uma mutação proposital no planner derruba os snapshots. `dotnet build -c Release -warnaserror` limpo.

**Ajustes em relação ao plano original**
- Respondido o achado da M2: o LarpCity respeita `LARP_DATA_DIR`/`LARP_CACHE_DIR` (os próprios `.bat` dele definem as duas).
- `FrameGenMultiplier` é `int?` (nulo = o runtime decide) em vez de `int = 2`, pelo mesmo motivo do F10. `ReflexMode` também é anulável.
- O `user.env` é lido pelo LL: o LarpCity real não tem esse arquivo (as notas da v1.3.0 pedem para refazer as linhas `$env:` do `launch.ps1` após cada UPDATE). O `user.env` resolve isso, porque o UPDATE nunca o substitui.
- **Fora da M3**: o wrapper Linux `linux/run.sh` (o código dele só existe dentro do pacote, e não baixei pacotes sem autorização; os argumentos dele precisam ser confirmados) e a checagem `nv-profile` (`supportsNvProfilePathCheck`), que precisa de elevação e cabe na tela de diagnóstico da M4. No Linux o LL continua usando o wrapper Wine/Proton configurado.
- O LL ainda tem **um** perfil compartilhado na interface: o LarpCity usa o mesmo perfil que o `larp-amd`. Perfis por runtime (`ProfilesByRuntime`) e telas guiadas por capacidade (DittoSR ficou oculto no combo até lá) são da M4. *(Feito na M4.)*
- O `options.ini` continua sendo traduzido pelo `LarpOptionsEnvironmentMapper` (que espelha o `launch.ps1` do `larp-amd`) também no LarpCity, porque o `launch.ps1` do LarpCity não está no repositório. Variáveis que só o `larp-amd` documenta (ex.: `LARP_FSR_FG_PROXY`, `LARP_KEEP_GAME_TAA`) continuam sendo passadas ao LarpCity; **não foi verificado** se ele as ignora. Confirmar com o `launch.ps1` do pacote LarpCity é pendência da M4/M5.

### M4 — Frontend Multi-Runtime (`LL.App`) · **Concluída**
- [x] **Perfis por runtime**: `LauncherStateStore` guarda um `LaunchProfile` por runtime (`ProfilesByRuntime`); trocar a instalação ativa para outro runtime troca o perfil, e cada runtime volta com o que tinha. Canal escolhido e "incluir RC" também ficam por runtime.
- [x] **Atualizações**: runtime → canal (*Automático* = canal recomendado para o hardware) → release, com RCs opcionais (pill `RC`). Cartão do pacote: asset e tamanho, origem do SHA-256 (digest do GitHub, `SHA256SUMS.txt`, notas) ou aviso de que não há SHA-256 e o LL vai recusar; escolha FULL/UPDATE só quando existe instalação gerenciada do mesmo canal para servir de base (pastas locais nunca são base). Aviso de cache em três estados + desconhecido, com a frase original das notas. Lista de instaladas com pills de runtime/canal, atualizada quando outra tela muda as instalações. Erros de instalação (`runtime.checksum_*`, `update_base_*`, `asset_*`) têm mensagens próprias.
- [x] **Gráficos/Controles por capacidade**: pill *Configurando para* com runtime e canal; DittoSR, multiplicador de geração de quadros, Reflex, resolução e escala, `--card-budget`, idioma do jogo, touchpad/háptico/força dos gatilhos só aparecem quando o manifesto declara. `extraOptions` do manifesto viram `CheckBox`/`ComboBox`/`TextBox` filtrados por SO e GPU; só valores diferentes do padrão são gravados (o menu F10 do LarpCity continua mandando no resto). "Padrão do runtime" não grava nada.
- [x] **Rótulos traduzidos** em todos os combos (`enum.*`, `option.*`), incluindo Diagnóstico e o resumo do assistente. Chaves de catálogo sem tradução (fork do usuário) mostram o id/`LARP_*`, nunca `[missing:]`.
- [x] **Jogar e cabeçalho**: pills de runtime/canal no seletor de instalações; aviso quando o canal ativo não é feito para o hardware, sugerindo o canal certo (lançar continua permitido); importação diz como a pasta foi detectada (*detectada como LarpCity, canal Windows · AMD*); cabeçalho mostra nome do runtime + tag quando o id não o inclui.
- [x] **Assistente**: `RuntimeCatalog.RecommendRuntimes` (Core, testado) segue a regra do §6 — NVIDIA/Windows → LarpCity `windows-nvidia`; AMD/Windows → LarpCity `windows-amd` e `larp-amd` destacados; Intel → `windows-arc`; Linux → `linux-proton`. Mostra só releases estáveis do canal; instala pelo fluxo por runtime. A etapa 3 usa a recomendação do adaptador do runtime ativo. Sem catálogo, o fluxo antigo do `larp-amd` continua.
- [x] **Configurações → Catálogo de Runtimes**: lista (nome, id, canais, *Embutido*/*Seu catálogo*), arquivos ignorados com caminho e mensagem, pasta do usuário, *Abrir pasta de catálogos* e *Recarregar catálogos*.
- [x] Tokens `LlRuntimeLarpAmd*`, `LlRuntimeLarpCity*`, `LlRuntimeCustom*` (Bg/Border/Fg, Dark e Light) e estilos `ll-runtime-badge` / `ll-channel-badge`; zero hex nas views.
- [x] Governança nova: toda chave literal passada a `Translate`/`SetStatus` no `LL.App` precisa existir no `pt-BR.json` (pegou uma chave que eu tinha removido por engano). Paridade pt-BR ↔ en-US mantida.
- [x] Testes: 12 novos (313 no total) — Atualizações (filtro por canal/RC, FULL/UPDATE sobre base gerenciada, erro de checksum), Gráficos/Controles por capacidade e `extraOptions`, perfis por runtime, Configurações, aviso de compatibilidade, recomendação de runtime. Mutações propositais (gravar valores padrão, aviso sempre vazio, chave removida) derrubam os testes. Capturas headless novas: `v11_updates_larpcity.png`, `v11_graphics.png`, `v11_settings_catalog.png`.

**Correções depois da M4 (2026-12-09)**
- O GitHub responde `[]` em `GET /repos/larpcity/larp/releases` embora as 60 releases existam e abram uma a uma (`/releases/tags/{tag}`, `/releases/latest`). O LarpCity aparecia sem nenhuma versão em todos os canais. O `GitHubReleaseClient` agora cai para `/tags` + `/releases/tags/{tag}` quando a lista vem vazia e guarda listas por 10 minutos, porque essa leitura custa ~26 das 60 consultas anônimas por hora.
- Trocar de runtime em Atualizações busca as versões dele; o acesso automático à aba só repete a busca se ainda não houve sucesso para o runtime selecionado (antes repetia sempre que a lista estava vazia, gastando a cota).
- Verificação do LL que falha (inclusive por limite do GitHub) aparece no cartão em vez de "O LL está atualizado".

**LarpCity mudou de servidor (2026-12-10)**
- O LarpCity agora publica em um Forgejo próprio, `https://git.larpcity.xyz/larpcity/larp` (Forgejo 17, API compatível com Gitea). O `source` do manifesto aceita `"kind": "forgejo"` (ou `"gitea"`) com `"baseUrl"` = origem https do servidor; o LL monta `<baseUrl>/api/v1/repos/<owner>/<repo>/releases?limit=50&page=N` (até 2 páginas, cache de 10 minutos). `"github"` continua o padrão.
- As releases do Forgejo têm os mesmos campos do GitHub, mas **sem `digest` por asset**: a integridade vem do `SHA256SUMS.txt` (ou `sha256.txt`, usado até a v1.2.6) ou da tabela nas notas (v1.3.0). Conferido ao vivo: as 64 releases carregam e cada canal acha seu FULL (v1.3.0 estável; Arc só tem RC).
- Instalações já feitas não mudam: o id do runtime continua `larpcity`.

**Avaliação: LarpCity Neo (`git.larpcity.xyz/larpcity/larpcity-neo`, experimental)**
- Reescrita em C++23 com a camada de GPU/shaders em Rust do LarpCity (`06c7b857`, v1.2.6-rc.2; a build AMD usa a de `v1.2.4-amd`). Releases `neo-t1`…`neo-t6`, só Windows NVIDIA e AMD, só pacotes FULL (~135 MB, sem UPDATE), pasta raiz `LarpNeo\`, `bin\larp.exe`, checksums em `sha256.txt` (NVIDIA) e `sha256-amd.txt` (AMD).
- A linha de comando é a mesma do LarpCity (`--lang` global; `run <exe> --execute --console --stream-budget --card-budget -- …`) e o `launch.ps1` dela usa as mesmas variáveis (`LARP_DATA_DIR`, `LARP_CACHE_DIR`, `LARP_DLSS_PATH`, `LARP_FSR_PATH`…). O que o LL monta hoje para o LarpCity é aceito.
- **Implementado (2026-12-10)**: `runtimes-catalog/larpcity-neo.json` (id `larpcity-neo`, família `larpcity`, fonte Forgejo, canais `windows-nvidia` / `windows-amd` só com FULL e `checksumAssetNames` `sha256.txt` / `sha256-amd.txt`, mesmas regras de changelog do LarpCity). Capacidades reduzidas ao que foi confirmado: `--card-budget` e `nv-profile` sim; `--lang` (só inglês), UPDATE, `user.env`, Linux, DittoSR, Reflex, multiplicador de FG e DualSense nativo não.
- Campo novo `"experimental": true`: o runtime vai para o fim do catálogo, nunca é destacado no assistente nem vira runtime padrão, e ganha a pill **Experimental** (paleta Warning) em Atualizações, Jogar, Gráficos/Controles, assistente e Configurações; Atualizações mostra um aviso ao selecioná-lo.
- Saves: o Neo usa o mesmo `data/` compartilhado que todos os runtimes. (Uma primeira versão separava os saves dele em `data-runtimes/`; foi removida a pedido do usuário, porque o save não depende do runtime e trocar de runtime não deve perder progresso.) Pastas locais também passaram a usar o `data/` compartilhado; o LL copia uma vez os saves mais recentes delas para lá. O cache de shaders continua separado por runtime: uma opção para compartilhá-lo foi testada e removida, porque cada runtime traduz os shaders de um jeito, recompila tudo e o LarpCity chega a esvaziar o store de DirectStorage gerado por outro runtime.
- Detecção de pasta local com prioridade 110 (acima do LarpCity): `README-NEO.txt`, `copy-from-larp.cmd`, `bin/package.txt` ou `BUILD.txt` com `neo-t<N>`; tag lida do nome da pasta (`neo-t6`).
- Conferido ao vivo: 6 releases; NVIDIA e AMD escolhem o FULL do neo-t6 e acham o hash do zip no arquivo de checksum certo. **Não conferido**: o conteúdo real do zip (não baixei os ~130 MB); `requiredDirectories` ficou vazio por isso.

**Avaliação: VODKA (`github.com/skuza-oss/vodka`, experimental)**
- Fork do larp em Rust (GPL-3.0), só NVIDIA RTX e CPU com AVX2. Lança releases com muita frequência (v0.1.0…v0.5.5, nenhuma marcada como pré-release). Cada release tem só `vodka-win64.zip` (~17 MB, sem pasta raiz: `vodka.exe`, `vodka-launcher.exe`, `shader-replace/`, `scripts/get-runtimes.ps1`, `README.md`, `CHANGELOG.md`, `licenses/`) e `SHA256SUMS.txt`.
- O zip não traz o Direct3D 12 Agility SDK 1.620.2 (`D3D12\` ao lado do exe; o Windows 11 24H2 não tem `ID3D12Device15`), nem DLSS, Streamline, MFG Unlocker, FSR, XeSS ou SDL3. O `scripts/get-runtimes.ps1` do próprio pacote baixa tudo isso de NuGet, NVIDIA, AMD, Intel e SDL, com SHA-256 fixo e assinatura Authenticode.
- A linha de comando é a do larp (`run <exe> --execute --console … --card-budget … -- …`, sem `--lang`), com as mesmas variáveis `LARP_*`. A diferença é que `LARP_MFG_UNLOCKER` é o caminho da DLL, não `0`/`1`. As pastas padrão ficam ao lado do `vodka.exe` (`dlss`, `fsr`, `xess`, `streamline`, `shader-replace`).
- **Implementado (2026-12-11)**: `runtimes-catalog/vodka.json` (família `generic-larp`, canal `windows-nvidia` só FULL, `executableRelativePaths` `vodka.exe`, `requiredDirectories` `shader-replace`, detecção por `vodka.exe` / `vodka-launcher.exe` com prioridade 120). Campos novos:
  - `packageLayout.setup`: script `.ps1` dentro do pacote, argumentos só com tokens simples e `completedWhenFilesExist`. O LL roda o script depois de instalar e antes de ativar; se falhar, apaga a pasta nova. Também roda antes de lançar enquanto faltar algum arquivo.
  - Capacidade `mfgUnlockerTakesDllPath`.
  - O executável passou a vir do catálogo em `LarpRuntimeManager` (antes era fixo em `bin/larp.exe`).
  - Instalações de canal único ficam em `runtimes/vodka/<tag>/`.
  - Correção (2026-12-11): a primeira instalação pelo app falhou sem aviso visível. O LL chama o Windows PowerShell 5.1, que deixa `$PSScriptRoot` vazio nos valores padrão do `param()`, e o `get-runtimes.ps1` quebrava no `Join-Path` da primeira linha. O manifesto agora passa `-Destination {installDir}` (o token vira a pasta da instalação). A tela de Atualizações mostra as linhas do script durante a instalação e o status ficou logo abaixo da barra de progresso. Um teste roda o PowerShell de verdade com um script de mesmo `param()`.
- Conferido ao vivo: a v0.5.5 escolhe `vodka-win64.zip`, e o hash do `SHA256SUMS.txt` bate com o `digest` do GitHub. A lista de arquivos do zip foi lida pelo diretório central, sem baixar o pacote. **Não conferido**: o `get-runtimes.ps1` de verdade não foi executado (nos testes, um executor falso faz o papel do PowerShell), e o jogo não foi aberto.

**Avaliação: MiniXS (`github.com/Androtim/MiniXS`, experimental)**
- Fork do `larpcity/larp` em Rust (GPL-3.0-or-later), focado em pouca RAM/VRAM, para NVIDIA e AMD no Windows. Cada release tem só `MiniXS.exe` (~35 MB, shaders de substituição embutidos) e `MiniXS.exe.sha256` (linha no formato do `sha256sum`). As 2.2.0-rc e 2.1.3-rc vêm marcadas como pré-release; a última estável conferida é a v2.1.2.
- A linha de comando é a do LarpCity (conferida em `apps/larp/src/lib.rs`): `--lang` global, `run <exe> --execute --console … --stream-budget … --card-budget …`. Upscaler, escala, geração de quadros (gerador e multiplicador), Reflex, DittoSR e DualSense usam os mesmos nomes e valores do LarpCity (`crates/larp-game/src/settings.rs`). Um `--lang` sem tradução (it, ru) cai no idioma do sistema ou em inglês. Respeita `LARP_DATA_DIR` e `LARP_CACHE_DIR`.
- O Agility SDK 1.620.2 não vem junto: `MiniXS.exe get-d3d12` baixa o pacote do NuGet para `D3D12\` ao lado do exe e confere o SHA-256 de cada DLL.
- **Implementado (2026-12-12)**: `runtimes-catalog/minixs.json` (família `larpcity`, canal único `windows` para NVIDIA e AMD, só FULL, `^MiniXS\.exe$`, detecção por `MiniXS.exe` com prioridade 115, regras de changelog para o aviso "Shader-cache notice" / "shader-cache compatible"). Mudanças no LL:
  - O instalador aceita um asset `.exe` solto (`LarpUpdateService.UnpackPackage`): depois de conferido o SHA-256, ele vira o único arquivo da pasta, com o nome do release. Nomes com separador, `:` ou ponto inicial são recusados.
  - `packageLayout.setup.script` pode ser um dos `executableRelativePaths` do próprio pacote (`RuntimeSetupStep.RunsProgram`); o programa roda direto, sem PowerShell, e a mensagem de falha é a última linha do stderr.
  - `metadataFilesAny` vazio em um catálogo quer dizer que nenhum arquivo de metadados é exigido para importar uma pasta local.
- **Não conferido**: o `MiniXS.exe` de verdade não foi baixado nem executado (nos testes, um executor falso faz o papel do `get-d3d12`), e o jogo não foi aberto. `supportsNvProfilePathCheck` e `supportsUserEnvFile` ficaram desligados.

**Avaliação: VIctory Bogdy (`git.victorybogdy.com/victory-bogdy/victory-bogdy`, experimental)**
- Fork do VODKA/larp em Rust (GPL-3.0), focado em AMD Radeon; NVIDIA e Intel sem verificação em jogo. O projeto saiu de `git.gtahub.st/ByBogdy/victory-bogdy` (que fica só como histórico) para um Forgejo próprio, com os mesmos releases.
- O repositório mistura releases: o motor (`v2.4.0`, `v2.5.0`), o launcher deles (`launcher-v*`), `engine-catalog` e `deps-v1`. O canal aceita só tags `vX.Y.Z`.
- Cada release do motor traz o zip `victory-bogdy-vX.Y.Z-windows-x64-x86-64-v3.zip` dividido em partes de 48 MiB (`.zip.001` a `.004`), um `victory-amd.exe` solto e `SHA256SUMS.txt` com o hash do zip **inteiro** e do exe. O zip já traz `D3D12/`, `fsr/`, `xess/`, `SDL3.dll`, os shaders de substituição e `scripts/` (`PLAY_AMD.ps1`, `PREPARE_AMD.ps1`, `ENV_AMD.ps1`, `CHECK_DEPS_AMD.ps1`).
- O motor lê `BOGDY_*` / `VICTORY_*` (as variáveis `LARP_*` foram renomeadas) e quem as define é o `scripts/PLAY_AMD.ps1` (PowerShell 7), conforme a placa. O script aceita `-GameDirectory`, `-DataDirectory`, `-CacheDirectory` e `-LogDirectory` e roda `victory-amd.exe run <título> --execute --console … -- -skipToIIS`.
- **Implementado (2026-12-17)**: `runtimes-catalog/victory-bogdy.json` (família `generic-larp`, canal único `windows-amd-nvidia`, só FULL, `fullAssetPattern` na parte `.001`, detecção por `victory-amd.exe` / `scripts/PLAY_AMD.ps1` com prioridade 125). Mudanças no LL:
  - Pacote em partes (`SplitArchiveParts`, `RuntimeAssetSelection.Parts`): baixa cada parte, junta na ordem e confere o SHA-256 do arquivo juntado. Parte faltando no meio é recusada (`runtime.split_parts_invalid`).
  - `packageLayout.launch` (`RuntimeLaunchScript`): o LL inicia o script do próprio pacote em vez do programa, passando as pastas dele por tokens. Exige PowerShell 7 (`runner.pwsh_missing`) e Windows.
  - Graphics e Controls avisam que as opções do LL não valem para esse runtime (o menu F10 do jogo é que manda).
- **Não conferido**: o zip de verdade não foi baixado no CI (os testes montam um zip dividido com a mesma forma) e o jogo não foi aberto. A lista de releases e o `SHA256SUMS.txt` da v2.5.0 foram lidos ao vivo. O fechamento suave (Parar) atua no PowerShell, que não tem janela; o *Forçar parada* encerra a árvore inteira.

**Ficou fora da M4**
- Checagem `nv-profile` no Diagnóstico (`supportsNvProfilePathCheck`): precisa de elevação (UAC) e de confirmar os argumentos do `nv-profile` no pacote do LarpCity. Também não incluí `RuntimeId`/`ChannelId` no pacote de logs.
- Modal "Adicionar fork do GitHub" (opcional no §6): hoje o fork entra copiando um `.json` para a pasta aberta pelo cartão e recarregando.
- Pasta local sem canal detectado (ex.: zip `Larp` do LarpCity): aparece sem pill de canal e não serve de base para UPDATE; falta deixar o usuário escolher o canal.
- Continuam pendentes da M3: `linux/run.sh` e a verificação do mapeamento do `options.ini` contra o `launch.ps1` do LarpCity.

### M5 — Validação Visual, CI & Doc-Sync Final · **Concluída**
- [x] **Correção de inicialização em combos traduzidos (`Controls`, `Graphics`, `Diagnostics`)**: `ControlsViewModel`, `GraphicsViewModel` e `DiagnosticsViewModel` agora invalidam `_optionsLocale` / `_optionsSignature` em `CurrentLocaleChanged`. Na inicialização real (`App.axaml.cs`), os ViewModels são instanciados antes do `LoadCatalogs()`, então o cache mantinha `[missing:enum.trigger_strength.*]` (e equivalentes) porque `CurrentLocaleCode` permanecia `pt-BR`. Coberto por teste dedicado em `AppViewModelsAndGovernanceTests`.
- [x] **Validação visual headless (M4 + M5)**: inspeção visual das capturas `v11_updates_larpcity.png`, `v11_graphics.png`, `v11_controls_larpcity.png`, `v11_settings_catalog.png`, `fixed_dark.png`, `fixed_light.png` e telas em inglês (`v10_en_*`).
- [x] **Publicação restrita a Windows e Linux**: removidos `osx-arm64` e `osx-x64` da matriz de publicação em `.github/workflows/release.yml`, de `.github/scripts/New-ReleaseNotes.ps1` e de `docs/CI_CD.md` (mantendo compilação e testes em `macos-latest` no `ci.yml`).

---

## 10. Veredito de Extensibilidade

Com essa divisão (**Manifestos JSON declarativos em `runtimes-catalog/` + Adaptadores por família em `LL.Core.Runtimes`**):
- Adicionar um **novo fork baseado em `larp`/`larpcity`/`larp-amd`** exigirá **apenas 1 arquivo `.json`** (e zero recompilação);
- Adicionar um **novo canal ou plataforma dentro de um runtime existente** exigirá **apenas 1 objeto no array `channels[]`** do manifesto;
- Mudanças em código C# só serão necessárias se surgir uma derivada com protocolo de execução ou formato de configuração inteiramente novo, caso em que basta implementar um novo `IRuntimeAdapter` sem tocar nas telas nem na infraestrutura de atualização/armazenamento.
