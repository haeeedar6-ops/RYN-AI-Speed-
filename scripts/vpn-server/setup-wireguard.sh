#!/usr/bin/env bash
# RYN-AI-Speed | يحوّل VPS (Ubuntu/Debian) إلى سيرفر WireGuard ويولّد ملفات عملاء جاهزة للاستيراد في التطبيق.
#
# تشغيل (كمستخدم root):
#   bash setup-wireguard.sh --country nl --city ams --clients 3
# إضافة عملاء لاحقاً:
#   bash setup-wireguard.sh --country nl --city ams --add 2
# النتيجة: /root/ryn-clients/nl-ams-01.conf ...   (حمّلها بـ scp ثم أضفها في تطبيق RYN)
set -euo pipefail

COUNTRY=""; CITY="srv"; CLIENTS=0; ADD=0; PORT=51820; DNS="1.1.1.1, 9.9.9.9"; ENDPOINT=""
OUT_DIR="${RYN_OUT_DIR:-/root/ryn-clients}"; WG_DIR="${RYN_WG_DIR:-/etc/wireguard}"
SUBNET="10.66.66"; DRY_RUN="${RYN_DRY_RUN:-0}"

usage() { sed -n '2,9p' "$0"; exit 1; }
while [ $# -gt 0 ]; do
  case "$1" in
    --country)  COUNTRY="${2,,}"; shift 2 ;;
    --city)     CITY="${2,,}"; shift 2 ;;
    --clients)  CLIENTS="$2"; shift 2 ;;
    --add)      ADD="$2"; shift 2 ;;
    --port)     PORT="$2"; shift 2 ;;
    --dns)      DNS="$2"; shift 2 ;;
    --endpoint) ENDPOINT="$2"; shift 2 ;;
    -h|--help)  usage ;;
    *) echo "خيار غير معروف: $1"; usage ;;
  esac
done

[[ "$COUNTRY" =~ ^[a-z]{2}$ ]] || { echo "خطأ: --country يجب أن يكون رمز دولة من حرفين (nl, de, us...)"; exit 1; }
[[ "$CITY" =~ ^[a-z0-9]{2,12}$ ]] || { echo "خطأ: --city أحرف إنجليزية/أرقام فقط (2-12)"; exit 1; }
[[ "$PORT" =~ ^[0-9]{2,5}$ ]] && [ "$PORT" -ge 1024 ] && [ "$PORT" -le 65535 ] || { echo "خطأ: --port غير صالح"; exit 1; }
[[ "$CLIENTS" =~ ^[0-9]+$ && "$ADD" =~ ^[0-9]+$ ]] || { echo "خطأ: العدد يجب أن يكون رقماً"; exit 1; }
[[ "$DNS" =~ ^[0-9a-fA-F.:,\ ]+$ ]] || { echo "خطأ: --dns غير صالح"; exit 1; }
if [ "$CLIENTS" -eq 0 ] && [ "$ADD" -eq 0 ]; then CLIENTS=3; fi
if [ "$DRY_RUN" != "1" ] && [ "$(id -u)" -ne 0 ]; then echo "شغّل السكربت كـ root (sudo)."; exit 1; fi

# ---- توليد مفاتيح WireGuard (wg إن وُجد، وإلا openssl) ----
gen_private() {
  if command -v wg >/dev/null 2>&1; then wg genkey
  else openssl genpkey -algorithm X25519 -outform DER | tail -c 32 | base64 -w0; echo; fi
}
pub_from_private() {
  if command -v wg >/dev/null 2>&1; then printf '%s' "$1" | wg pubkey
  else
    { printf '\x30\x2e\x02\x01\x00\x30\x05\x06\x03\x2b\x65\x6e\x04\x22\x04\x20'; printf '%s' "$1" | base64 -d; } \
      | openssl pkey -inform DER -pubout -outform DER | tail -c 32 | base64 -w0; echo
  fi
}
gen_psk() { if command -v wg >/dev/null 2>&1; then wg genpsk; else openssl rand -base64 32; fi; }

mkdir -p "$OUT_DIR" "$WG_DIR"; chmod 700 "$OUT_DIR" "$WG_DIR"
umask 077
STATE="$WG_DIR/ryn-state"

if [ "$DRY_RUN" != "1" ] && [ ! -f "$WG_DIR/wg0.conf" ]; then
  echo ">> تثبيت WireGuard..."
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -y && apt-get install -y wireguard wireguard-tools iptables curl
fi

if [ -z "$ENDPOINT" ]; then
  ENDPOINT="$(curl -4 -fsS --max-time 8 https://ifconfig.me 2>/dev/null || true)"
  [ -n "$ENDPOINT" ] || { echo "تعذّر اكتشاف عنوان IP العام. استخدم --endpoint IP_أو_دومين"; exit 1; }
fi
[[ "$ENDPOINT" =~ ^[A-Za-z0-9.-]{3,253}$ ]] || { echo "خطأ: --endpoint غير صالح"; exit 1; }

NEW_SERVER=0
if [ ! -f "$WG_DIR/wg0.conf" ]; then
  NEW_SERVER=1
  SERVER_PRIV="$(gen_private)"; SERVER_PUB="$(pub_from_private "$SERVER_PRIV")"
  printf '%s' "$SERVER_PRIV" > "$WG_DIR/server_private.key"; printf '%s' "$SERVER_PUB" > "$WG_DIR/server_public.key"
  IFACE="${RYN_IFACE:-$(ip route get 1.1.1.1 2>/dev/null | awk '{for(i=1;i<=NF;i++) if($i=="dev"){print $(i+1); exit}}')}"
  IFACE="${IFACE:-eth0}"
  cat > "$WG_DIR/wg0.conf" <<CONF
[Interface]
Address = ${SUBNET}.1/24
ListenPort = ${PORT}
PrivateKey = ${SERVER_PRIV}
PostUp = iptables -t nat -A POSTROUTING -s ${SUBNET}.0/24 -o ${IFACE} -j MASQUERADE; iptables -A FORWARD -i wg0 -j ACCEPT; iptables -A FORWARD -o wg0 -j ACCEPT
PostDown = iptables -t nat -D POSTROUTING -s ${SUBNET}.0/24 -o ${IFACE} -j MASQUERADE; iptables -D FORWARD -i wg0 -j ACCEPT; iptables -D FORWARD -o wg0 -j ACCEPT
CONF
  echo 1 > "$STATE"
  if [ "$DRY_RUN" != "1" ]; then
    echo 'net.ipv4.ip_forward=1' > /etc/sysctl.d/99-ryn-wireguard.conf
    sysctl -p /etc/sysctl.d/99-ryn-wireguard.conf >/dev/null
  fi
fi

SERVER_PUB="$(cat "$WG_DIR/server_public.key")"
PORT_FILE="$(awk -F' *= *' '/^ListenPort/{print $2}' "$WG_DIR/wg0.conf")"
NEXT="$(cat "$STATE")"
TOTAL=$(( CLIENTS + ADD ))
[ $(( NEXT + TOTAL )) -le 250 ] || { echo "حد أقصى 250 عميلاً لكل سيرفر"; exit 1; }

for ((n = 0; n < TOTAL; n++)); do
  IDX=$(( NEXT + n )); NUM="$(printf '%02d' "$IDX")"
  C_PRIV="$(gen_private)"; C_PUB="$(pub_from_private "$C_PRIV")"; PSK="$(gen_psk)"
  C_IP="${SUBNET}.$(( IDX + 1 ))"
  FILE="$OUT_DIR/${COUNTRY}-${CITY}-${NUM}.conf"
  cat >> "$WG_DIR/wg0.conf" <<PEER

[Peer]
# ${COUNTRY}-${CITY}-${NUM}
PublicKey = ${C_PUB}
PresharedKey = ${PSK}
AllowedIPs = ${C_IP}/32
PEER
  # AllowedIPs = 0.0.0.0/0, ::/0  => كل الحركة (IPv4 وIPv6) تدخل النفق: لا تسرّب IPv6، ويفعّل قاطع الاتصال في ويندوز.
  cat > "$FILE" <<CLIENT
[Interface]
PrivateKey = ${C_PRIV}
Address = ${C_IP}/32
DNS = ${DNS}

[Peer]
PublicKey = ${SERVER_PUB}
PresharedKey = ${PSK}
AllowedIPs = 0.0.0.0/0, ::/0
Endpoint = ${ENDPOINT}:${PORT_FILE:-$PORT}
PersistentKeepalive = 25
CLIENT
  chmod 600 "$FILE"
  echo ">> $FILE"
done
echo $(( NEXT + TOTAL )) > "$STATE"

if [ "$DRY_RUN" != "1" ]; then
  if command -v ufw >/dev/null 2>&1 && ufw status | grep -q "Status: active"; then ufw allow "${PORT_FILE:-$PORT}/udp" >/dev/null; fi
  systemctl enable wg-quick@wg0 >/dev/null 2>&1 || true
  if systemctl is-active --quiet wg-quick@wg0; then wg syncconf wg0 <(wg-quick strip wg0); else systemctl start wg-quick@wg0; fi
  echo
  echo "تم. تذكّر: افتح المنفذ UDP ${PORT_FILE:-$PORT} في جدار الحماية الخاص بمزوّد الاستضافة (Security Group)."
fi
echo "ملفات العملاء في: $OUT_DIR  (كل ملف لجهاز واحد؛ لا تشاركه)"
