Set-Location 'c:\Users\Milan\OneDrive\Bureaublad\Development\PhoenixMode'
git add -A 2>&1 | Out-File "$env:TEMP\gitlog.txt" -Append
git commit -m "Initial commit: PhoenixMode app with Discord integration" 2>&1 | Out-File "$env:TEMP\gitlog.txt" -Append
git branch -M main 2>&1 | Out-File "$env:TEMP\gitlog.txt" -Append
git remote add origin https://github.com/MilanVos/PhoenixMode.git 2>&1 | Out-File "$env:TEMP\gitlog.txt" -Append
git push -u origin main 2>&1 | Out-File "$env:TEMP\gitlog.txt" -Append
