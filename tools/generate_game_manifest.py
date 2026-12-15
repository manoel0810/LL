#!/usr/bin/env python3
"""
Gera um manifesto JSON estruturado com caminho relativo, nome, extensão, tamanho e SHA-256
de todos os arquivos de uma pasta de jogo (para validação de integridade no LL).

Uso padrão:
    python tools/generate_game_manifest.py

Uso personalizado:
    python tools/generate_game_manifest.py --root "A:\\GTA6.Xbox.v1.0.2.1-CYBERLEEK" --output "game-integrity.json" --workers 4
"""

from __future__ import annotations

import argparse
import concurrent.futures
import hashlib
import json
import os
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

DEFAULT_ROOT = Path(r"A:\GTA6.Xbox.v1.0.2.1-CYBERLEEK")
DEFAULT_OUTPUT = Path("game-integrity-manifest.json")
CHUNK_SIZE = 8 * 1024 * 1024  # 8 MiB


def compute_sha256(file_path: Path) -> str:
    with file_path.open("rb") as handle:
        if hasattr(hashlib, "file_digest"):
            return hashlib.file_digest(handle, "sha256").hexdigest().lower()

        digest = hashlib.sha256()
        while chunk := handle.read(CHUNK_SIZE):
            digest.update(chunk)
        return digest.hexdigest().lower()


def scan_entry(root: Path, file_path: Path) -> dict[str, Any]:
    rel = file_path.relative_to(root).as_posix()
    stat = file_path.stat()
    return {
        "relativePath": rel,
        "name": file_path.name,
        "extension": file_path.suffix.lower(),
        "sizeBytes": stat.st_size,
        "sha256": compute_sha256(file_path),
    }


def collect_files(root: Path) -> list[Path]:
    files: list[Path] = []
    for current_root, _, filenames in os.walk(root):
        base = Path(current_root)
        for filename in filenames:
            candidate = base / filename
            if candidate.is_file():
                files.append(candidate)
    files.sort(key=lambda p: p.relative_to(root).as_posix().lower())
    return files


def build_manifest(root: Path, workers: int) -> dict[str, Any]:
    files = collect_files(root)
    total = len(files)
    entries: list[dict[str, Any]] = []

    if workers <= 1:
        for index, file_path in enumerate(files, start=1):
            entries.append(scan_entry(root, file_path))
            if index % 50 == 0 or index == total:
                print(f"[{index}/{total}] {file_path.name}", file=sys.stderr)
    else:
        completed = 0
        with concurrent.futures.ThreadPoolExecutor(max_workers=workers) as pool:
            future_map = {pool.submit(scan_entry, root, fp): fp for fp in files}
            for future in concurrent.futures.as_completed(future_map):
                entry = future.result()
                entries.append(entry)
                completed += 1
                if completed % 50 == 0 or completed == total:
                    print(f"[{completed}/{total}] {entry['relativePath']}", file=sys.stderr)

        entries.sort(key=lambda item: item["relativePath"].lower())

    total_size = sum(int(item["sizeBytes"]) for item in entries)
    return {
        "schemaVersion": 1,
        "generatedAtUtc": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "sourceFolderName": root.name,
        "totalFiles": len(entries),
        "totalSizeBytes": total_size,
        "files": entries,
    }


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Varre uma pasta de jogo e gera um JSON estruturado com caminho relativo, nome, extensão e SHA-256."
    )
    parser.add_argument(
        "--root",
        type=Path,
        default=DEFAULT_ROOT,
        help=f"Pasta raiz a ser varrida (padrão: {DEFAULT_ROOT}).",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=DEFAULT_OUTPUT,
        help=f"Arquivo JSON de saída (padrão: {DEFAULT_OUTPUT}).",
    )
    parser.add_argument(
        "--workers",
        type=int,
        default=min(4, max(1, os.cpu_count() or 2)),
        help="Número de threads paralelas para cálculo do SHA-256 (padrão: até 4).",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    root = args.root.resolve()
    if not root.is_dir():
        print(f"Erro: pasta não encontrada: {root}", file=sys.stderr)
        return 1

    print(f"Varrendo '{root}' com {max(1, args.workers)} thread(s)...", file=sys.stderr)
    manifest = build_manifest(root, max(1, args.workers))

    output_path = args.output.resolve()
    output_path.parent.mkdir(parents=True, exist_ok=True)
    with output_path.open("w", encoding="utf-8", newline="\n") as handle:
        json.dump(manifest, handle, indent=2, ensure_ascii=False)
        handle.write("\n")

    print(
        f"Manifesto salvo em '{output_path}' ({manifest['totalFiles']} arquivo(s), {manifest['totalSizeBytes']} bytes).",
        file=sys.stderr,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
