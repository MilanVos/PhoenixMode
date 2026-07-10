@echo off
pushd "c:\Users\Milan\OneDrive\Bureaublad\Development\PhoenixMode"
git init
git add -A
git commit -m "Initial commit: PhoenixMode app with Discord integration"
git branch -M main
git remote add origin https://github.com/MilanVos/PhoenixMode.git
git push -u origin main
echo GITPUSH_DONE
popd
