# PowerShell 7 ships with Roslyn. Inspect declarations without loading the application.
$ErrorActionPreference = 'Stop'
$counts = @{}
$files = Get-ChildItem -Path "$PSScriptRoot/../Snet.Deploy", "$PSScriptRoot" -Filter '*.cs' -Recurse -File |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
foreach ($file in $files) {
    $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText((Get-Content -LiteralPath $file.FullName -Raw))
    $types = 0
    foreach ($node in $tree.GetRoot().DescendantNodes()) {
        $kind = $node.GetType().Name
        if ($kind -in 'ClassDeclarationSyntax','RecordDeclarationSyntax','StructDeclarationSyntax','InterfaceDeclarationSyntax','EnumDeclarationSyntax') {
            $types++
        }
        if ($kind -in 'PropertyDeclarationSyntax','ConstructorDeclarationSyntax','MethodDeclarationSyntax','ClassDeclarationSyntax','RecordDeclarationSyntax') {
            $counts[$kind]++
            if ($node.GetLeadingTrivia().ToFullString() -notmatch '<summary>') {
                throw "$file $($node.Identifier) needs XML documentation"
            }
            $comment = $node.GetLeadingTrivia().ToFullString()
            if ($kind -ne 'PropertyDeclarationSyntax') {
                foreach ($parameter in $node.ParameterList.Parameters) {
                    $name = [regex]::Escape($parameter.Identifier.Text)
                    if ($comment -notmatch ('<param name="' + $name + '">\s*[^<\s]')) {
                        throw "$file $($node.Identifier) needs documentation for $($parameter.Identifier)"
                    }
                }
            }
            if ($kind -eq 'MethodDeclarationSyntax' -and $node.ReturnType.ToString() -ne 'void' -and $comment -notmatch '<returns>\s*[^<\s]') {
                throw "$file $($node.Identifier) needs return-value documentation"
            }
            if ($node.Identifier.Text -cnotmatch '^[A-Z][a-zA-Z0-9]*$') {
                throw "$file $($node.Identifier) must use PascalCase"
            }
        }
        if ($kind -eq 'ParameterSyntax' -and $node.Parent.Parent.GetType().Name -ne 'RecordDeclarationSyntax' -and $node.Identifier.Text -cnotmatch '^(_|[a-z][a-zA-Z0-9]*)$') {
            throw "$file $($node.Identifier) must use camelCase"
        }
        if ($kind -eq 'VariableDeclaratorSyntax' -and $node.Parent.Parent.GetType().Name -eq 'FieldDeclarationSyntax' -and $node.Parent.Parent.Modifiers.ToString() -notmatch 'public|const' -and $node.Identifier.Text -cnotmatch '^[a-z][a-zA-Z0-9]*$') {
            throw "$file $($node.Identifier) must use camelCase"
        }
    }
    if ($types -ne 1) { throw "$file contains $types type declarations" }
}
if ($files.Count -eq 0) { throw 'No C# sources found' }
Write-Output "$($files.Count) files checked"
$counts
