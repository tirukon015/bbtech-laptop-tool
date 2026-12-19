#!/usr/bin/env bash
# Signs Windows programs with BBTech's code-signing certificate (Authenticode, SHA-256, RFC 3161 timestamp) and
# refuses to finish unless each file then carries a signature. Works on Linux and on Windows (Git Bash).
#
#   build/sign.sh "<file.exe>" ["<file2.exe>" ...]
#
# The certificate's private key never touches this script or the repository: it stays with the signing service
# (or hardware) named by these environment variables. Set them as GitHub Actions secrets or in a root-only file.
#
#   BBTECH_SIGN_PROVIDER   ESIGNER (SSL.com eSigner) | DIGICERTONE (DigiCert KeyLocker) | AZUREKEYVAULT |
#                          GOOGLECLOUD | AWS | PKCS12 (a certificate file: rehearsals only, never a release)
#   BBTECH_SIGN_KEYSTORE   what the provider calls the keystore (see docs/CODE-SIGNING.md); a file path for PKCS12
#   BBTECH_SIGN_STOREPASS  the provider's credential (never printed)
#   BBTECH_SIGN_ALIAS      the certificate's name at the provider (optional for some providers)
#   BBTECH_SIGN_KEYPASS    second credential where the provider has one (eSigner: the TOTP secret)
#   BBTECH_SIGN_TSA        timestamp authority; default http://timestamp.digicert.com
#   BBTECH_SIGN_RELEASE=1  a real release: PKCS12 is refused
set -euo pipefail
JSIGN_VERSION=7.7
JSIGN_SHA256=61045bff112a523422fc0a8aa90b45c3606666608ad07b180809adc25dea4db1
[ "$#" -ge 1 ] || { echo "usage: build/sign.sh <file.exe> [...]" >&2; exit 64; }

missing=()
for v in BBTECH_SIGN_PROVIDER BBTECH_SIGN_KEYSTORE BBTECH_SIGN_STOREPASS; do [ -n "${!v:-}" ] || missing+=("$v"); done
if [ "${#missing[@]}" -gt 0 ]; then
  echo "SIGNING IS NOT CONFIGURED. Missing: ${missing[*]}" >&2
  echo "Nothing was signed. A release must not be published from this state. See docs/CODE-SIGNING.md." >&2
  exit 2
fi
provider=$(printf %s "$BBTECH_SIGN_PROVIDER" | tr a-z A-Z)
case "$provider" in ESIGNER|DIGICERTONE|AZUREKEYVAULT|GOOGLECLOUD|AWS|PKCS12) ;; *) echo "Unknown BBTECH_SIGN_PROVIDER '$provider'." >&2; exit 2 ;; esac
if [ "$provider" = PKCS12 ] && [ "${BBTECH_SIGN_RELEASE:-0}" = 1 ]; then
  echo "A certificate file (PKCS12) is for rehearsals only. A release is signed through a signing service or hardware." >&2; exit 2
fi

cache="${BBTECH_SIGN_CACHE:-${RUNNER_TEMP:-${XDG_CACHE_HOME:-$HOME/.cache}}/bbtech-sign}"; mkdir -p "$cache"
jar="$cache/jsign-$JSIGN_VERSION.jar"
# Read through standard input: given a Windows path, sha256sum puts a backslash in front of the hash.
sum() { if command -v sha256sum >/dev/null; then sha256sum < "$1" | cut -c1-64; else shasum -a 256 < "$1" | cut -c1-64; fi; }
if [ ! -f "$jar" ] || [ "$(sum "$jar")" != "$JSIGN_SHA256" ]; then
  curl -fsSL -o "$jar.part" "https://github.com/ebourg/jsign/releases/download/$JSIGN_VERSION/jsign-$JSIGN_VERSION.jar"
  [ "$(sum "$jar.part")" = "$JSIGN_SHA256" ] || { rm -f "$jar.part"; echo "The signing tool's download does not match its pinned SHA-256. Nothing was signed." >&2; exit 3; }
  mv "$jar.part" "$jar"
fi

# Credentials go to the tool through the environment (env:NAME), never on a command line that a process list could show.
args=(--storetype "$provider" --keystore "$BBTECH_SIGN_KEYSTORE" --storepass env:BBTECH_SIGN_STOREPASS --alg SHA-256
      --tsaurl "${BBTECH_SIGN_TSA:-http://timestamp.digicert.com}" --tsmode RFC3161 --tsretries 4 --tsretrywait 8
      --name "BBTech Laptop Tool" --replace)
[ -z "${BBTECH_SIGN_ALIAS:-}" ] || args+=(--alias "$BBTECH_SIGN_ALIAS")
[ -z "${BBTECH_SIGN_KEYPASS:-}" ] || args+=(--keypass env:BBTECH_SIGN_KEYPASS)

run_jsign() {
  if command -v java >/dev/null 2>&1; then java -jar "$jar" "$@"
  elif command -v docker >/dev/null 2>&1; then
    # No Java here: run the same tool in a container that sees only the tool and the folders of the files to sign.
    local mounts=(-v "$cache:$cache:ro") seen="" d
    for f in "$@"; do if [ -f "$f" ]; then d=$(cd "$(dirname "$f")" && pwd); case "$seen" in *"|$d|"*) ;; *) mounts+=(-v "$d:$d"); seen="$seen|$d|";; esac; fi; done
    docker run --rm --user "$(id -u):$(id -g)" -e BBTECH_SIGN_STOREPASS -e BBTECH_SIGN_KEYPASS "${mounts[@]}" eclipse-temurin:21-jre java -jar "$jar" "$@"
  else echo "Java (or Docker) is needed to run the signing tool." >&2; exit 3; fi
}

for f in "$@"; do
  [ -f "$f" ] || { echo "No such file: $f" >&2; exit 66; }
  abs="$(cd "$(dirname "$f")" && pwd)/$(basename "$f")"
  before=$(sum "$abs")
  run_jsign "${args[@]}" "$abs" >/dev/null
  [ "$(sum "$abs")" != "$before" ] || { echo "The file did not change: it was not signed: $f" >&2; exit 4; }
  echo "signed: $(basename "$f")  sha256 $(sum "$abs")"
done
