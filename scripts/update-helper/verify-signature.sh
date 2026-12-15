#!/bin/bash
# verify-signature.sh — DeviceMaster Linux update: publisher-authenticity check (issue #143, SecurityStack #41).
#
# Source this file and call:  dm_verify_signature <tarball> <sigfile>
# It returns 0 only when <tarball> carries a detached CMS signature (<sigfile>) made by the owner's
# Certum code-signing certificate. This is the Linux mirror of the Windows Authenticode pin in
# src/DeviceMaster.Core/Updating/Signing.cs: the signature must (1) verify and chain to the pinned
# Certum root in certum-codesign-ca.pem, and (2) be made by a certificate whose subject is the owner's
# exact identity — each relative distinguished name present exactly once, so a second CN=/O=/… can't
# smuggle in a different value — issued by a "Certum " CA. The helper installs releases as root, so
# "the download wasn't corrupted" (the .sha256) is not enough; this proves WE published it.
#
# The pins below are the real values. Only tests override them (with a throwaway fixture CA/identity):
#   DM_CA_FILE, DM_PIN_CN, DM_PIN_O, DM_PIN_L, DM_PIN_ST, DM_PIN_C, DM_PIN_ISSUER_PREFIX

_dm_vs_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
: "${DM_CA_FILE:=$_dm_vs_dir/certum-codesign-ca.pem}"
: "${DM_PIN_CN:=Open Source Developer Elliot Borst}"
: "${DM_PIN_O:=Open Source Developer}"
: "${DM_PIN_L:=Wollongong}"
: "${DM_PIN_ST:=New South Wales}"
: "${DM_PIN_C:=AU}"
: "${DM_PIN_ISSUER_PREFIX:=Certum }"

# Echo the single value of one field from an openssl "-nameopt multiline" dump, or nothing if the field
# is absent or appears more than once (the "exactly once" rule from Signing.cs.UniqueRdn).
_dm_unique_field() { # $1 = long field name (e.g. commonName), $2 = multiline name dump
  awk -v k="$1" '
    { line=$0; sub(/^[[:space:]]+/,"",line)
      eq=index(line," = "); if (eq==0) next
      key=substr(line,1,eq-1); val=substr(line,eq+3)
      sub(/[[:space:]]+$/,"",key)
      if (key==k) { v=val; n++ } }
    END { if (n==1) print v }' <<<"$2"
}

# dm_verify_signature <tarball> <sigfile>  →  0 if signed by the owner, non-zero otherwise (fail-closed).
dm_verify_signature() {
  local tarball="$1" sig="$2" work subj iss cn o l st c isscn
  [ -s "$tarball" ] || { echo "signature check: no tarball to verify"; return 1; }
  [ -s "$sig" ]     || { echo "signature check: release has no signature (.sig) — refusing to install"; return 1; }
  [ -r "$DM_CA_FILE" ] || { echo "signature check: pinned CA bundle missing ($DM_CA_FILE) — refusing"; return 1; }
  command -v openssl >/dev/null 2>&1 || { echo "signature check: openssl is not installed — refusing"; return 1; }

  work=$(mktemp -d) || return 1

  # (1) signature valid + chains to the pinned Certum root + certificate within its validity window.
  # -signer writes the certificate(s) openssl actually VERIFIED as the signer, so a decoy cert merely
  # embedded in the message cannot stand in for the real signer in the identity check below.
  if ! openssl cms -verify -binary -content "$tarball" -inform DER -in "$sig" \
        -CAfile "$DM_CA_FILE" -purpose any -signer "$work/signer.pem" -out /dev/null 2>"$work/err"; then
    echo "signature check: does not verify against the pinned Certum root — refusing to install"
    sed 's/^/  openssl: /' "$work/err" >&2 2>/dev/null
    rm -rf "$work"; return 1
  fi
  if [ "$(grep -c -- '-----BEGIN CERTIFICATE-----' "$work/signer.pem" 2>/dev/null)" != 1 ]; then
    echo "signature check: expected exactly one verified signer — refusing"; rm -rf "$work"; return 1
  fi

  # (2) owner-identity pin on the verified signer certificate.
  subj=$(openssl x509 -in "$work/signer.pem" -noout -subject -nameopt multiline,utf8 2>/dev/null)
  iss=$(openssl x509 -in "$work/signer.pem" -noout -issuer  -nameopt multiline,utf8 2>/dev/null)
  rm -rf "$work"
  cn=$(_dm_unique_field commonName "$subj")
  o=$(_dm_unique_field organizationName "$subj")
  l=$(_dm_unique_field localityName "$subj")
  st=$(_dm_unique_field stateOrProvinceName "$subj")
  c=$(_dm_unique_field countryName "$subj")
  isscn=$(_dm_unique_field commonName "$iss")

  if [ "$cn" = "$DM_PIN_CN" ] && [ "$o" = "$DM_PIN_O" ] && [ "$l" = "$DM_PIN_L" ] \
     && [ "$st" = "$DM_PIN_ST" ] && [ "$c" = "$DM_PIN_C" ] \
     && [ -n "$isscn" ] && [ "${isscn#"$DM_PIN_ISSUER_PREFIX"}" != "$isscn" ]; then
    return 0
  fi
  echo "signature check: signed by \"${cn:-unknown}\" (issuer \"${isscn:-unknown}\"), not DeviceMaster's publisher — refusing"
  return 1
}
