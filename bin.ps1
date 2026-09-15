Get-ChildItem -Path . -Directory -Recurse -Force |
    Where-Object { $_.Name -eq "bin" -or $_.Name -eq "obj" } |
    Remove-Item -Recurse -Force