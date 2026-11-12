# Runs after the package is installed. The menu entry of the application and the
# icons of the theme have to be told to the system, otherwise the entry shows up
# only after a restart of the session. (The packager writes the shebang itself.)
set -e

if [ -x /usr/bin/update-desktop-database ]; then
  update-desktop-database /usr/share/applications || true
fi

if [ -x /usr/bin/gtk-update-icon-cache ]; then
  gtk-update-icon-cache -f -t /usr/share/icons/hicolor || true
fi

exit 0
