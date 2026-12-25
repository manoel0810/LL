# Beyound Larp

Sucessor modular e orientado a dados do **Larp Launcher (LL)**, construído em **Tauri v2 (Rust + TypeScript / Svelte 5 + Vite)** para runtimes de compatibilidade Xbox Series X|S (sem assets de jogos — BYOF).

## Arquitetura orientada a dados

- **Zero código para novos runtimes**: adicionar ou atualizar um runtime exige apenas um manifesto JSON em `catalog/v2/` (ou em `catalog-user/` no workspace local).
- **Precedência do Catálogo V2**:
  1. `Bundled` (`catalog/v2/` embutido no app)
  2. `Remote` (`catalog-remote/`, sincronizado via ETag/304 + verificação obrigatória de SHA-256; URL sobrescrevível por `BEYOUND_LARP_CATALOG_URL`)
  3. `User` (`catalog-user/`, suporta manifestos V2 e adaptador automático para V1 legado)
- **Isolamento por runtime**: cada runtime opera em `environments/<runtimeId>/` com `data/`, `cache/` e `logs/` próprios; saves compartilham ou isolam via **Save Vault** (NTFS junction / symlink Unix).
- **Delegação nativa**: runtimes com launcher próprio (`delegate-launcher`) são abertos diretamente, com opção de fallback `direct-cli`.
- **Schema dinâmico de opções**: combina `manifest.config.options` com `launcher-options.json` externo, perfis nomeados em JSON (import/export) e preset automático de VRAM.
- **Segurança e integridade**: verificação SHA-256 obrigatória em dependências, releases de runtimes, sync de catálogo e self-update; pacotes de diagnóstico sanitizam usuário, `HOME` e e-mails.

## Estrutura

```text
beyound-larp/
├── locales/             # pt-BR.json, en-US.json (paridade de chaves validada por teste)
├── src/
│   ├── components/      # DynamicOptionForm, PaletteStudio, SetupReviewModal
│   ├── lib/             # ipc.ts, i18n.ts, theme.ts
│   ├── pages/           # Play, Runtimes, Saves, System, Logs, Settings
│   └── styles/          # tokens.css (14 tokens), shell.css, components.css
├── src-tauri/src/       # catalog, config_engine, deps, diagnostics, installer,
│                        # isolation, launcher, migration, platform, preflight,
│                        # saves, updater, workspace
└── tests/               # Validação do Catálogo V2, contraste WCAG AA e i18n
```

## Desenvolvimento

> No Windows PowerShell, use `npm.cmd` e `npx.cmd` caso `ExecutionPolicy` bloqueie `.ps1`.

```bash
cd beyound-larp
npm.cmd install
npm.cmd run check
npm.cmd run build
npm.cmd test
```

Backend Rust:

```bash
cargo test --manifest-path beyound-larp/src-tauri/Cargo.toml --lib
cargo clippy --manifest-path beyound-larp/src-tauri/Cargo.toml --all-targets -- -D warnings
```

Executar em modo desktop:

```bash
cd beyound-larp
npx.cmd tauri dev
```

## Migração do LL v1

Na aba **Save Vault**, o Beyound Larp detecta automaticamente o workspace legado (`%LOCALAPPDATA%\LL` no Windows) e oferece migração **não-destrutiva** de:
- Pasta do jogo (`launcher-settings.json`)
- Saves (`data/7952987A/saves`) para o perfil ativo com backup prévio
- Instalações locais detectadas pelo Catálogo V2

Os arquivos originais do LL v1 nunca são modificados ou removidos.

## Catálogo V2 e CI/CD

- Schema oficial: [`catalog/schema/runtime-v2.schema.json`](../catalog/schema/runtime-v2.schema.json)
- Manifestos e índice com SHA-256: [`catalog/v2/`](../catalog/v2/)
- Workflow de release (Windows x64 e Linux x64): [`.github/workflows/beyound-larp-release.yml`](../.github/workflows/beyound-larp-release.yml) — disparado por tags `beyound-larp-v*` ou `workflow_dispatch`, gerando `SHA256SUMS.txt`.

## Aviso legal (BYOF)

O Beyound Larp **não** baixa, embute ou distribui arquivos de jogos, firmwares, chaves criptográficas ou assets proprietários.
