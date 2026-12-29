#!/usr/bin/env python3
"""임시 프로젝트에서 배포용 분석기, IDE 수정, 빌드 치환과 추적을 실제 컴파일러로 검증해요."""
import hashlib
from difflib import unified_diff
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from xml.sax.saxutils import quoteattr

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TOOLS = ROOT / "Tools~/Determinism"
CORE = ROOT / "Source~/Math/DeterministicLockstep.Determinism.csproj"
MARKER = "[assembly: Deterministic]"


def run(folder, *args, errors=None, failure=None):
    result = subprocess.run(["dotnet", *args], cwd=folder, capture_output=True, timeout=180,
                            encoding="utf-8", errors="replace",
                            env=dict(os.environ, DOTNET_CLI_UI_LANGUAGE="en-US", MSBUILDDISABLENODEREUSE="1"))
    text = result.stdout + result.stderr
    actual = set(re.findall(r"error (DLDET\d+):", text))
    if (bool(result.returncode) != bool(errors or failure) or actual != (errors or set()) or
            (failure and failure not in text) or
            re.search(r"error (?!DLDET)\w+\d+:|AD0001|CS8032|CS9057", text)):
        raise RuntimeError(f"dotnet {' '.join(args)}\n{text}")
    return text


def check(folder):
    source = folder / "Rules.cs"
    shutil.copyfile(HERE / "Rules.cs", source)
    original = source.read_bytes()
    (folder / "Rules.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <WarningsAsErrors>$(WarningsAsErrors);DLDET005;DLDET008</WarningsAsErrors>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include={quoteattr(str(CORE))} /></ItemGroup>
  <Import Project={quoteattr(str(TOOLS / 'Deterministic.targets'))} />
</Project>""", encoding="utf-8")

    build = ("build", "-c", "Release", "--no-restore", "-m:1")
    app = "bin/Release/net10.0/Rules.dll"
    rewrite = "-p:DeterministicRewriteMath=true"
    trace = "-p:DeterministicTraceMath=true"
    run(folder, "restore")
    run(folder, *build, errors={"DLDET003"})
    run(folder, *build, rewrite)
    if run(folder, app).strip() != "OK":
        raise RuntimeError("추적을 끈 빌드에서 출력이 발생했습니다.")
    versions = {"치환": run(folder, app, "version")}
    generated, = (folder / "obj/Release/net10.0/Deterministic").glob("*/Rules.cs")
    changed = generated.read_text(encoding="utf-8-sig")
    if not all(text in changed for text in ["StableMathF.Sin", "(float)(time + time)", "Other.Sin(time)", "nameof(M.Sin)"]):
        raise RuntimeError("일부 치환이 누락되었거나 다른 메서드까지 바꿨습니다.")
    if "DeterminismTrace.Record" in changed:
        raise RuntimeError("일반 빌드에 추적 호출이 남았습니다.")

    run(folder, *build, rewrite, trace)
    report = run(folder, app, "trace")
    versions["추적"] = run(folder, app, "version")
    expected = (HERE / "expected.txt").read_text(encoding="utf-8")
    if report != expected:
        raise RuntimeError("계산 결과를 일부러 바꿨다면 RewriteRules.VERSION도 올리세요.\n" +
                           "".join(unified_diff(expected.splitlines(True), report.splitlines(True), "expected", "actual")))
    run(folder, *build, rewrite)
    if run(folder, app).strip() != "OK" or source.read_bytes() != original:
        raise RuntimeError("빌드가 원본을 고쳤거나 추적 DLL을 재사용했습니다.")
    digest = hashlib.sha256(report.encode()).hexdigest()
    print(f"[OK] 빌드 치환, 추적 {len(report.splitlines()) - 1}건, 증분 빌드와 원본 보존, SHA256={digest}", flush=True)

    invalid = folder / "Bad.cs"
    invalid.write_text("""using System;
class Bad {
    double Miss(double x) => Math.Sin(x) + Math.Log(x, 2);
    int Roll() => Random.Shared.Next();
    int Tick() => DateTime.Now.Minute;
    int Hash() => (1, 2).GetHashCode();
}
""", encoding="utf-8")
    log = run(folder, *build, rewrite, errors={"DLDET001", "DLDET002", "DLDET003", "DLDET004"})
    if "Bad.cs(3," not in log:
        raise RuntimeError("진단 위치가 원본을 가리키지 않습니다.")
    invalid.write_text("""using System.Collections.Generic;
using System.Linq;
class Bad {
    int Pick(Dictionary<int, int> units) => units.OrderBy(e => e.Value).First().Key;
    System.Threading.Tasks.Task Wait() => System.Threading.Tasks.Task.Delay(1);
}
""", encoding="utf-8")
    # 전체 경고를 오류로 처리하지 않아도 두 규칙만 골라 빌드를 막을 수 있어야 한다.
    run(folder, *build, rewrite, "-p:TreatWarningsAsErrors=false", errors={"DLDET005", "DLDET008"})
    invalid.unlink()
    source.write_bytes(original.replace(MARKER.encode(), b""))
    run(folder, *build)  # 표시하지 않은 화면 어셈블리는 검사하지 않는다.
    run(folder, *build, rewrite, failure="[assembly: DeterministicLockstep.Determinism.Deterministic]")
    source.write_bytes(original)
    run(folder, *build, rewrite, "-p:RunAnalyzers=false", failure="RunAnalyzers")
    run(folder, *build, trace, failure="DeterministicRewriteMath")
    run(folder, *build, errors={"DLDET003"})

    # 저장소의 소스에는 format을 실행하지 않는다.
    run(folder, "format", "analyzers", "--no-restore", "--diagnostics", "DLDET003", "--severity", "info")
    if source.read_bytes() == original:
        raise RuntimeError("IDE 수정 도구가 로드되지 않았습니다.")
    run(folder, *build)
    run(folder, app)
    versions["원본"] = run(folder, app, "version")
    if versions["치환"] != versions["추적"] or versions["치환"] == versions["원본"]:
        raise RuntimeError(f"치환 설정과 버전이 맞지 않습니다. {versions}")
    print("[OK] 치환 설정이 다르면 버전도 달라지고, 추적만 켠 빌드는 같아요.", flush=True)
    print("[OK] 원본 위치와 미지원 호출 검사, 표시하지 않은 어셈블리, IDE 전체 수정", flush=True)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="Deterministic rules ") as name:
        check(Path(name))
