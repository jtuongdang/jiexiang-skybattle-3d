#!/usr/bin/env bash
# Save Gmail SMTP app-password settings locally for later server installation.
# Password is read interactively, never passed in argv or printed.
set -euo pipefail
mail_config_dir="${XDG_CONFIG_HOME:-$HOME/.config}/skybattle"
mail_config_path="$mail_config_dir/email-login.env"
read -r -p 'Sender Gmail address: ' mail_sender
[[ $mail_sender =~ ^[A-Za-z0-9._%+-]+@gmail\.com$ ]] || { echo 'Enter a Gmail address.' >&2; exit 1; }
read -r -s -p 'Google app password (hidden): ' mail_app_password
printf '\n'
mail_app_password=${mail_app_password// /}
[[ $mail_app_password =~ ^[A-Za-z0-9]{16}$ ]] || { unset mail_app_password; echo 'Google app password must contain 16 letters/digits.' >&2; exit 1; }
umask 077
mkdir -p "$mail_config_dir"
mail_temporary=$(mktemp "$mail_config_dir/email-login.XXXXXX")
trap 'rm -f "$mail_temporary"' EXIT
{
    printf 'EmailLogin__Enabled=true\nEmailLogin__Host=smtp.gmail.com\nEmailLogin__Port=587\n'
    printf 'EmailLogin__Username=%s\nEmailLogin__FromAddress=%s\n' "$mail_sender" "$mail_sender"
    printf 'EmailLogin__Password=%s\n' "$mail_app_password"
} > "$mail_temporary"
unset mail_app_password
chmod 600 "$mail_temporary"
mv "$mail_temporary" "$mail_config_path"
printf 'Saved private SMTP settings to: %s\n' "$mail_config_path"
printf 'No server changes or email sends were performed.\n'
