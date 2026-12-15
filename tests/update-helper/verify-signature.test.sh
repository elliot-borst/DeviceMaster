#!/bin/bash
# Self-contained test for scripts/update-helper/verify-signature.sh (issue #143).
# Generates a throwaway fixture CA (standing in for Certum's root) and exercises dm_verify_signature
# with DM_CA_FILE / DM_PIN_* pointed at the fixture, so the real security logic is tested without the
# real signing token. Needs only bash + openssl. Run:  bash tests/update-helper/verify-signature.test.sh
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
SUT="$HERE/../../scripts/update-helper/verify-signature.sh"
W=$(mktemp -d); trap 'rm -rf "$W"' EXIT
pass=0; fail=0
ok()   { echo "  PASS: $1"; pass=$((pass+1)); }
bad()  { echo "  FAIL: $1"; fail=$((fail+1)); }
# assert_accept <desc> <tarball> <sig> ; assert_reject <desc> <tarball> <sig>
assert_accept() { if ( dm_verify_signature "$2" "$3" >/dev/null 2>&1 ); then ok "$1"; else bad "$1 (expected accept, got reject)"; fi; }
assert_reject() { if ( dm_verify_signature "$2" "$3" >/dev/null 2>&1 ); then bad "$1 (expected reject, got ACCEPT)"; else ok "$1"; fi; }

# ---- fixture CAs ----
mkca() { # $1 = dir name
  local d="$W/$1"; mkdir -p "$d"
  # CN starts with "Certum " so leaves it issues exercise the real default issuer-prefix pin
  openssl req -x509 -newkey rsa:2048 -noenc -keyout "$d/ca.key" -out "$d/ca.pem" -days 3650 \
    -subj "/C=PL/O=Fixture/CN=Certum Fixture $1 CA" -addext basicConstraints=critical,CA:TRUE >/dev/null 2>&1
}
# mkleaf <ca-dir> <out-name> <subj>  — leaf with codeSigning EKU, signed by the CA
mkleaf() {
  local ca="$W/$1" out="$W/$2" subj="$3"
  openssl req -newkey rsa:2048 -noenc -keyout "$out.key" -out "$out.csr" -subj "$subj" >/dev/null 2>&1
  openssl x509 -req -in "$out.csr" -CA "$ca/ca.pem" -CAkey "$ca/ca.key" -days 365 \
    -extfile <(printf 'extendedKeyUsage=codeSigning\nbasicConstraints=CA:FALSE\n') -out "$out.pem" >/dev/null 2>&1
}
mkca certum        # the "trusted" fixture root (pinned via DM_CA_FILE)
mkca rogue         # an untrusted root
OWNER="/C=AU/ST=New South Wales/L=Wollongong/O=Open Source Developer/CN=Open Source Developer Elliot Borst"
mkleaf certum owner   "$OWNER"
mkleaf certum attacker "/C=AU/ST=New South Wales/L=Wollongong/O=Evil/CN=Totally Not Elliot"
mkleaf rogue  rogueowner "$OWNER"   # owner DN, but chains to the untrusted root

# ---- fixture payload ----
printf 'device master linux build payload\n' > "$W/app.tar.gz"
sign() { # <leaf> <out.sig> [extra certfile to embed]
  local leaf="$1" out="$2"; shift 2
  local extra=(); [ $# -gt 0 ] && extra=(-certfile "$1")
  openssl cms -sign -binary -in "$W/app.tar.gz" -signer "$W/$leaf.pem" -inkey "$W/$leaf.key" \
    ${extra[@]+"${extra[@]}"} -outform DER -out "$out" >/dev/null 2>&1
}
sign owner      "$W/good.sig"
sign attacker   "$W/attacker.sig"
sign rogueowner "$W/rogue.sig"
sign attacker   "$W/decoy.sig" "$W/owner.pem"   # attacker signs, embeds owner cert as a decoy
cp "$W/good.sig" "$W/tampsig.sig"; printf '\x00' | dd of="$W/tampsig.sig" bs=1 seek=40 count=1 conv=notrunc >/dev/null 2>&1
printf 'device master linux build payload TAMPERED\n' > "$W/app-tampered.tar.gz"

# ---- point the SUT at the fixture root (real pins otherwise) ----
export DM_CA_FILE="$W/certum/ca.pem"
# shellcheck source=/dev/null
. "$SUT"

echo "verify-signature.sh:"
assert_accept "owner signature over the real tarball"            "$W/app.tar.gz"          "$W/good.sig"
assert_reject "missing signature file"                           "$W/app.tar.gz"          "$W/nope.sig"
assert_reject "empty signature file"                             "$W/app.tar.gz"          /dev/null
assert_reject "content changed after signing"                    "$W/app-tampered.tar.gz" "$W/good.sig"
assert_reject "signature bytes corrupted"                        "$W/app.tar.gz"          "$W/tampsig.sig"
assert_reject "valid signer, wrong identity (attacker)"          "$W/app.tar.gz"          "$W/attacker.sig"
assert_reject "owner identity but chains to an untrusted root"   "$W/app.tar.gz"          "$W/rogue.sig"
assert_reject "attacker signs but embeds owner cert as a decoy"  "$W/app.tar.gz"          "$W/decoy.sig"

# issuer-prefix pin: same good signature, but require an issuer CN the fixture root doesn't carry
_save=$DM_PIN_ISSUER_PREFIX; DM_PIN_ISSUER_PREFIX="SomeOther CA "
assert_reject "signer issued by a CA outside the pinned prefix"  "$W/app.tar.gz"          "$W/good.sig"
DM_PIN_ISSUER_PREFIX=$_save

echo "result: $pass passed, $fail failed"
[ "$fail" -eq 0 ]
