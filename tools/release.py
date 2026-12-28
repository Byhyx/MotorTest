#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""一键发布 MotorTester：构建 -> 提交 -> 推送 -> 打 tag -> 创建 GitHub Release 并上传附件。

用法:
    release.bat [提交说明] [--skip-build] [--yes] [--dry-run] [--proxy URL] [--notes TEXT]

版本号来源: src/MotorTester.Wpf/MotorTester.Wpf.csproj 的 <Version>。
脚本会自动把同一版本写入 src/MotorTester.Updater/MotorTester.Updater.csproj。
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import socket
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

OWNER = "Byhyx"
REPO = "MotorTest"
API_BASE = f"https://api.github.com/repos/{OWNER}/{REPO}"
UPLOAD_BASE = f"https://uploads.github.com/repos/{OWNER}/{REPO}"

WPF_CSPROJ = Path("src/MotorTester.Wpf/MotorTester.Wpf.csproj")
UPDATER_CSPROJ = Path("src/MotorTester.Updater/MotorTester.Updater.csproj")
VERSION_RE = re.compile(r"<Version>\s*([^<\s]+)\s*</Version>")


class ReleaseError(Exception):
    pass


class Releaser:
    def __init__(self, args: argparse.Namespace) -> None:
        self.args = args
        self.root = Path(__file__).resolve().parent.parent
        self.proxy = self._resolve_proxy()
        self.token: str | None = None
        self.version = ""
        self.tag = ""
        self.head = ""
        self.commit_message = ""

    # ------------------------------------------------------------------ helpers
    @staticmethod
    def _proxy_reachable(url: str) -> bool:
        try:
            parsed = urllib.parse.urlparse(url)
            host = parsed.hostname
            if not host:
                return False
            port = parsed.port or (443 if parsed.scheme == "https" else 80)
            with socket.create_connection((host, port), timeout=1.5):
                return True
        except OSError:
            return False

    def _resolve_proxy(self) -> str | None:
        if self.args.proxy:
            return self.args.proxy
        candidates: list[str] = []
        for name in ("HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy"):
            value = os.environ.get(name)
            if value and value not in candidates:
                candidates.append(value)
        for key in ("http.proxy", "https.proxy"):
            result = subprocess.run(
                ["git", "-C", str(self.root), "config", "--get", key],
                capture_output=True, text=True, encoding="utf-8", errors="replace",
            )
            value = result.stdout.strip()
            if value and value not in candidates:
                candidates.append(value)
        for candidate in candidates:
            if self._proxy_reachable(candidate):
                return candidate
            print(f"[发布] 代理不可用，已忽略：{candidate}")
        return None

    def _git(self, *args: str, check: bool = True, network: bool = False) -> str:
        cmd = ["git", "-C", str(self.root)]
        if network:
            cmd += ["-c", "http.version=HTTP/1.1"]
            # 即使无可用代理也显式覆盖 gitconfig/env，避免走到失效的本地代理
            proxy = self.proxy or ""
            cmd += ["-c", f"http.proxy={proxy}", "-c", f"https.proxy={proxy}"]
        cmd += list(args)
        result = subprocess.run(
            cmd, capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
        if check and result.returncode != 0:
            detail = (result.stderr or result.stdout).strip()
            raise ReleaseError(f"git {' '.join(args)} 失败：{detail}")
        return result.stdout

    def _api(
        self,
        method: str,
        url: str,
        *,
        json_body: dict | None = None,
        raw_body: bytes | None = None,
        content_type: str | None = None,
        auth: bool = True,
        timeout: int = 60,
        allow_404: bool = False,
    ):
        headers = {
            "User-Agent": "MotorTester-Releaser",
            "Accept": "application/vnd.github+json",
        }
        if auth:
            headers["Authorization"] = f"Bearer {self._get_token()}"
        data = None
        if json_body is not None:
            data = json.dumps(json_body, ensure_ascii=False).encode("utf-8")
            headers["Content-Type"] = "application/json; charset=utf-8"
        elif raw_body is not None:
            data = raw_body
            headers["Content-Type"] = content_type or "application/octet-stream"

        request = urllib.request.Request(url, data=data, headers=headers, method=method)
        if self.proxy:
            opener = urllib.request.build_opener(
                urllib.request.ProxyHandler({"http": self.proxy, "https": self.proxy})
            )
        else:
            opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        try:
            with opener.open(request, timeout=timeout) as response:
                body = response.read()
                content_type_header = response.headers.get("Content-Type", "")
        except urllib.error.HTTPError as exc:
            body_text = exc.read().decode("utf-8", errors="replace")
            if exc.code == 404 and allow_404:
                return None
            message = body_text
            try:
                message = json.loads(body_text).get("message", body_text)
            except ValueError:
                pass
            raise ReleaseError(f"GitHub API {method} {url} 失败：HTTP {exc.code} {message}") from exc
        except urllib.error.URLError as exc:
            raise ReleaseError(
                f"无法访问 GitHub（{exc.reason}）。请检查网络/代理，或用 --proxy 指定代理。"
            ) from exc
        if "application/json" in content_type_header:
            return json.loads(body.decode("utf-8"))
        return body

    def _get_token(self) -> str:
        if self.token:
            return self.token
        token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN")
        if not token:
            username = self._git("config", "user.name", check=False).strip()
            payload = "protocol=https\nhost=github.com\n"
            if username:
                payload += f"username={username}\n"
            payload += "\n"
            result = subprocess.run(
                ["git", "-C", str(self.root), "credential", "fill"],
                input=payload, capture_output=True, text=True, encoding="utf-8", errors="replace",
                timeout=60,
            )
            for line in result.stdout.splitlines():
                if line.startswith("password="):
                    token = line[len("password="):].strip()
                    break
        if not token:
            raise ReleaseError(
                "未找到 GitHub 凭据。请确认 git 凭据管理器已登录（git credential-manager github login），"
                "或设置 GITHUB_TOKEN 环境变量。"
            )
        self.token = token
        return token

    def _read_version(self) -> str:
        text = (self.root / WPF_CSPROJ).read_text(encoding="utf-8")
        match = VERSION_RE.search(text)
        if not match:
            raise ReleaseError(f"无法从 {WPF_CSPROJ} 读取 <Version>")
        return match.group(1)

    def _sync_updater_version(self, version: str) -> bool:
        path = self.root / UPDATER_CSPROJ
        with path.open("r", encoding="utf-8", newline="") as handle:
            text = handle.read()
        updated = VERSION_RE.sub(lambda m: f"<Version>{version}</Version>", text, count=1)
        if updated == text or VERSION_RE.search(text) is None:
            return False
        with path.open("w", encoding="utf-8", newline="") as handle:
            handle.write(updated)
        return True

    def _remote_tag_commit(self, tag: str) -> str | None:
        out = self._git(
            "ls-remote", "--tags", "origin",
            f"refs/tags/{tag}", f"refs/tags/{tag}^{{}}",
            network=True,
        )
        light = peeled = None
        for line in out.splitlines():
            parts = line.split("\t", 1)
            if len(parts) != 2:
                continue
            sha, ref = parts[0].strip(), parts[1].strip()
            if ref.endswith("^{}"):
                peeled = sha
            else:
                light = sha
        return peeled or light

    # -------------------------------------------------------------------- steps
    def preflight(self) -> None:
        self.version = self._read_version()
        self.tag = f"v{self.version}"
        if self._sync_updater_version(self.version):
            print(f"[发布] 已同步 Updater 版本号为 {self.version}")

        branch = self._git("rev-parse", "--abbrev-ref", "HEAD").strip()
        if branch != "master":
            raise ReleaseError(f"当前分支为 {branch}，请切换到 master 后再发布。")
        self.head = self._git("rev-parse", "HEAD").strip()
        self.changes = self._git("status", "--porcelain")

        remote_tag_sha = self._remote_tag_commit(self.tag)
        print(f"[发布] 版本 {self.tag}，目标分支 master")
        if remote_tag_sha:
            if remote_tag_sha != self.head:
                if self._is_ancestor(remote_tag_sha, self.head):
                    raise ReleaseError(
                        f"{self.tag} 已发布，但当前有更新的提交。请先更新 <Version> 后再发布。"
                    )
                raise ReleaseError(f"远程标签 {self.tag} 与本地提交历史不一致，请先检查 git 状态。")
            if self.changes.strip():
                raise ReleaseError(
                    f"{self.tag} 已发布，但工作区还有未提交改动。请先更新 <Version> 后再发布。"
                )
            self.idempotent = True
            print(f"[发布] {self.tag} 已在当前提交发布过，将执行幂等发布（仅构建并补齐附件）。")
        else:
            self.idempotent = False
            if self.changes.strip():
                print("[发布] 待提交改动：")
                print(self.changes.rstrip())
            else:
                print("[发布] 工作区干净，无新提交。")

    def _is_ancestor(self, ancestor: str, descendant: str) -> bool:
        result = subprocess.run(
            ["git", "-C", str(self.root), "merge-base", "--is-ancestor", ancestor, descendant]
        )
        return result.returncode == 0

    def build(self) -> None:
        if self.args.skip_build:
            print("[发布] --skip-build，跳过构建。")
            return
        print("[发布] 执行 publish.bat ...")
        result = subprocess.run(["cmd", "/c", "publish.bat", "--inner"], cwd=str(self.root))
        if result.returncode != 0:
            raise ReleaseError(f"publish.bat 执行失败（退出码 {result.returncode}）")

    def commit(self) -> None:
        if self.idempotent:
            return
        self.commit_message = self.args.message or f"release: {self.tag}"
        self.changes = self._git("status", "--porcelain")
        if not self.changes.strip():
            print("[发布] 没有需要提交的改动。")
            return
        if not self.args.yes:
            answer = input("即将提交以上改动，继续？[y/N] ").strip().lower()
            if answer != "y":
                raise ReleaseError("已取消发布。")
        self._git("add", "-A")
        self._git("commit", "-m", self.commit_message)
        self.head = self._git("rev-parse", "HEAD").strip()
        print(f"[发布] 已提交：{self._git('log', '-1', '--format=%h %s').strip()}")

    def push(self) -> None:
        output = self._git("push", "origin", "HEAD:master", network=True)
        print("[发布] 已推送 master。" + (" " + output.strip() if output.strip() else ""))

    def tag_and_push(self) -> None:
        local = self._git("rev-parse", "-q", "--verify", f"refs/tags/{self.tag}", check=False).strip()
        if local and local != self.head:
            raise ReleaseError(f"本地标签 {self.tag} 指向其他提交，请删除后重试。")
        if not local:
            self._git("tag", self.tag, self.head)
        remote = self._remote_tag_commit(self.tag)
        if remote is None:
            self._git("push", "origin", f"refs/tags/{self.tag}", network=True)
            print(f"[发布] 已推送标签 {self.tag}。")
        else:
            print(f"[发布] 标签 {self.tag} 已存在于远程。")

    def _sha256(self, path: Path) -> str:
        digest = hashlib.sha256()
        with path.open("rb") as handle:
            for chunk in iter(lambda: handle.read(1024 * 1024), b""):
                digest.update(chunk)
        return digest.hexdigest()

    def publish_release(self) -> None:
        release = self._api("GET", f"{API_BASE}/releases/tags/{self.tag}", allow_404=True)
        if release is None:
            notes = self.args.notes
            if not notes:
                message = self.commit_message or self.args.message or self.tag
                notes = message if "\n" in message else f"## 更新内容\n\n- {message}"
            release = self._api(
                "POST", f"{API_BASE}/releases",
                json_body={
                    "tag_name": self.tag,
                    "name": self.tag,
                    "body": notes,
                    "draft": False,
                    "prerelease": False,
                },
            )
            print(f"[发布] 已创建 Release：{release['html_url']}")
        else:
            print(f"[发布] Release 已存在：{release['html_url']}")

        zip_path = self.root / "dist" / f"MotorTester_{self.tag}_win-x64.zip"
        sha_path = self.root / "dist" / f"MotorTester_{self.tag}_win-x64.zip.sha256"
        for path in (zip_path, sha_path):
            if not path.is_file():
                raise ReleaseError(f"缺少发布产物：{path}（请先运行 publish.bat）")
        recorded = sha_path.read_text(encoding="utf-8").strip().lower()
        actual_zip_hash = self._sha256(zip_path)
        if recorded != actual_zip_hash:
            raise ReleaseError("dist 下的 .sha256 与 zip 不一致，请重新运行 publish.bat。")

        existing = {asset["name"]: asset for asset in release.get("assets", [])}
        for path, content_type in ((zip_path, "application/zip"), (sha_path, "text/plain")):
            name = path.name
            digest = f"sha256:{self._sha256(path)}"
            old = existing.get(name)
            if old and old.get("digest") == digest:
                print(f"[发布] 附件 {name} 已是最新，跳过上传。")
                continue
            if old:
                self._api("DELETE", f"{API_BASE}/releases/assets/{old['id']}")
            print(f"[发布] 上传附件 {name}（{path.stat().st_size} 字节）...")
            upload_url = (
                f"{UPLOAD_BASE}/releases/{release['id']}/assets?name={urllib.parse.quote(name)}"
            )
            self._api(
                "POST", upload_url,
                raw_body=path.read_bytes(), content_type=content_type, timeout=600,
            )
            print(f"[发布] 附件 {name} 上传完成。")

        latest = self._api("GET", f"{API_BASE}/releases/latest", auth=False)
        if latest and latest.get("tag_name") == self.tag:
            print(f"[发布] 验证通过：匿名访问 /releases/latest 返回 {self.tag}。")
        else:
            print("[发布] 提示：/releases/latest 未返回当前版本（若发布的是旧版本 tag 属正常）。")

    # --------------------------------------------------------------------- main
    def run(self) -> None:
        self.preflight()
        if self.args.dry_run:
            print("[发布] --dry-run，仅显示计划，不执行构建/提交/推送/上传。")
            return
        self.build()
        self.commit()
        self.push()
        self.tag_and_push()
        self.publish_release()
        print("[发布] 全部完成。")


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="MotorTester 一键发布")
    parser.add_argument("message", nargs="?", default=None, help="git 提交说明（默认 release: v{version}）")
    parser.add_argument("--notes", default=None, help="GitHub Release 说明（默认使用提交说明）")
    parser.add_argument("--skip-build", action="store_true", help="跳过 publish.bat 构建")
    parser.add_argument("--yes", action="store_true", help="跳过提交确认")
    parser.add_argument("--dry-run", action="store_true", help="只显示发布计划，不执行")
    parser.add_argument("--proxy", default=None, help="HTTP(S) 代理，如 http://127.0.0.1:7897")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(sys.argv[1:] if argv is None else argv)
    try:
        Releaser(args).run()
    except ReleaseError as exc:
        sys.stdout.flush()
        print(f"[发布失败] {exc}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        sys.stdout.flush()
        print("\n[发布失败] 已中断。", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
