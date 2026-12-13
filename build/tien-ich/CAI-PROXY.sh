#!/bin/bash
# Cho máy proxy (nginx, Debian/Ubuntu) chuyển tiếp nguyên kết nối của SecureInstaller tới máy chủ.
# Dùng:  bash CAI-PROXY.sh <IP máy chủ> [cổng, mặc định 8443]      Gỡ:  bash CAI-PROXY.sh --go
# Chỉ thêm một tệp và một dòng vào nginx.conf; các trang đang chạy không đổi. Cấu hình sai thì tự trả lại như cũ.
set -eu
conf=/etc/nginx/nginx.conf
ours=/etc/nginx/secureinstaller-stream.conf
line="include $ours;  # SecureInstaller"
fail() { echo "LỖI: $*" >&2; exit 1; }

[ "$(id -u)" = 0 ] || fail "cần chạy bằng root (thêm sudo ở trước)."
command -v nginx >/dev/null || fail "máy này không có nginx."

backup=$(mktemp); cp -p "$conf" "$backup"
old=""; [ -f "$ours" ] && { old=$(mktemp); cp -p "$ours" "$old"; }
restore() { cp -p "$backup" "$conf"; if [ -n "$old" ]; then cp -p "$old" "$ours"; else rm -f "$ours"; fi; }

if [ "${1:-}" = "--go" ]; then
    grep -vF "$line" "$backup" > "$conf" || true
    rm -f "$ours"
    nginx -t || { restore; fail "cấu hình không hợp lệ, đã trả lại như cũ."; }
    systemctl reload nginx; echo "Đã gỡ phần chuyển tiếp của SecureInstaller."; exit 0
fi

ip=${1:-}; port=${2:-8443}
[[ "$ip" =~ ^[A-Za-z0-9.-]+$ ]] || fail "dùng: bash CAI-PROXY.sh <IP máy chủ> [cổng]"
[[ "$port" =~ ^[0-9]{1,5}$ ]] && [ "$port" -ge 1 ] && [ "$port" -le 65535 ] || fail "cổng không hợp lệ: $port"
timeout 5 bash -c "</dev/tcp/$ip/$port" 2>/dev/null || fail "từ máy proxy này không nối được tới $ip cổng $port. Kiểm tra máy chủ trước (MAY-CHU.cmd › 2)."

if nginx -T 2>/dev/null | grep -qE '^[[:space:]]*stream[[:space:]]*\{' && [ -z "$old" ]; then
    echo "nginx này đã có sẵn khối stream. Hãy tự thêm đoạn sau vào trong khối đó rồi chạy: nginx -t && systemctl reload nginx"
    printf '    server {\n        listen %s;\n        proxy_pass %s:%s;\n    }\n' "$port" "$ip" "$port"
    exit 1
fi
if [ -z "$old" ] && ss -ltnH "sport = :$port" | grep -q .; then fail "cổng $port trên máy proxy đang có chương trình khác dùng."; fi

# nginx của Debian/Ubuntu để phần chuyển tiếp TCP ở một gói riêng.
if ! nginx -V 2>&1 | grep -qE -- '--with-stream( |$)' && ! ls /etc/nginx/modules-enabled/*stream* >/dev/null 2>&1; then
    apt-get update -qq && apt-get install -y -qq libnginx-mod-stream || fail "không cài được libnginx-mod-stream."
fi

cat > "$ours" <<CONF
# SecureInstaller: chuyển tiếp nguyên kết nối, không mở HTTPS ở đây (máy trạm chỉ nhận đúng chứng chỉ của máy chủ).
stream {
    server {
        listen $port;
        proxy_pass $ip:$port;
        proxy_connect_timeout 5s;
        proxy_timeout 10m;
    }
}
CONF
if ! grep -qF "$line" "$conf"; then
    [ -z "$(tail -c1 "$conf")" ] || echo >> "$conf"
    echo "$line" >> "$conf"
fi
nginx -t || { restore; fail "cấu hình không hợp lệ, đã trả lại như cũ."; }
systemctl reload nginx
sleep 1
ss -ltnH "sport = :$port" | grep -q . || fail "nginx chưa nghe ở cổng $port. Xem: journalctl -u nginx -n 20"
if command -v ufw >/dev/null && ufw status | grep -q "Status: active"; then ufw allow "$port/tcp" >/dev/null; echo "Đã mở cổng $port trên ufw."; fi
echo "Xong. Máy trạm gọi tên miền của proxy ở cổng $port sẽ tới $ip:$port."
echo "Kiểm tra từ một máy trạm bằng KIEM-TRA-MANG.cmd."
