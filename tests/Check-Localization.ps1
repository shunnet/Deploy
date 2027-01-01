#requires -Version 7.4
# Check both catalogs and their static callers without loading the WPF application.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../Snet.Deploy'

function Read-LocalizationTable([string]$name) {
    $xml = [xml]::new()
    $xml.PreserveWhitespace = $true
    $xml.Load((Join-Path $project $name))
    $table = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    # Snet's XAML localization provider can resolve keys case-insensitively.
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $xml.SelectNodes('/root/data')) {
        $key = $entry.GetAttribute('name')
        $value = $entry.SelectSingleNode('value').InnerText
        if ([string]::IsNullOrWhiteSpace($key) -or [string]::IsNullOrEmpty($value)) {
            throw "$name has a missing key or empty value at '$key'"
        }
        if (!$names.Add($key)) { throw "$name has a duplicate or case-ambiguous key '$key'" }
        try { $format = [Text.CompositeFormat]::Parse($value) }
        catch { throw "$name invalid format for '$key': $($_.Exception.Message)" }

        # Compare a multiset, keeping formats and alignment but allowing reordered arguments.
        # Doubled braces are literal text, including quick command examples like {{Variable}}.
        $slots = foreach ($part in [regex]::Matches($value, '\{\{|\}\}|\{([0-9]+[^{}]*)\}')) {
            if ($part.Groups[1].Success) { $part.Groups[1].Value }
        }
        $table.Add($key, @{
            Arguments = $format.MinimumArgumentCount
            Signature = ($slots | Sort-Object -CaseSensitive) -join "`n"
        })
    }
    if ($table.Count -eq 0) { throw "$name contains no strings" }
    return $table
}

$base = Read-LocalizationTable 'Language.resx'
$english = Read-LocalizationTable 'Language.en.resx'
foreach ($key in $base.Keys) {
    if (!$english.ContainsKey($key)) { throw "Language.en.resx missing '$key'" }
    if ($base[$key].Signature -cne $english[$key].Signature) {
        throw "Placeholder or format mismatch for '$key'"
    }
}
foreach ($key in $english.Keys) {
    if (!$base.ContainsKey($key)) { throw "Language.resx missing '$key'" }
}

function Assert-ResourceReference([string]$key, [int]$argumentCount, [string]$location) {
    if (!$base.ContainsKey($key)) { throw "$location unknown localization key '$key'" }
    $expected = $base[$key].Arguments
    if ($argumentCount -ne $expected) {
        throw "$location '$key' expects $expected format arguments, got $argumentCount"
    }
}

$files = Get-ChildItem -LiteralPath $project, $PSScriptRoot -Recurse -File |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.Extension -in '.xaml', '.cs' }
$markup = $calls = $properties = 0
foreach ($file in $files) {
    $source = Get-Content -LiteralPath $file.FullName -Raw
    if ($file.Extension -eq '.xaml') {
        foreach ($attribute in ([xml]$source).SelectNodes('//@*')) {
            $value = $attribute.Value
            if ($value -match '\{local:Text\b') { throw "$file still uses inline bilingual markup" }
            foreach ($item in [regex]::Matches($value, '\{snet:Loc\s+(?:Snet\.Deploy:Language:)?([^}]+)\}')) {
                Assert-ResourceReference $item.Groups[1].Value 0 "$file $($attribute.Name)"
                $markup++
            }
        }
        continue
    }
    $builtins = $file.Name -eq 'QuickBuiltins.cs'
    if (!$builtins -and $source -notmatch '\b(Translate|Format|DisplayName|Description|TextExtension)\b') { continue }
    $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($source)
    foreach ($node in $tree.GetRoot().DescendantNodes()) {
        switch ($node.GetType().Name) {
            'ClassDeclarationSyntax' {
                if ($node.Identifier.ValueText -ceq 'TextExtension') { throw "$file reintroduces TextExtension" }
            }
            'MethodDeclarationSyntax' {
                if ($node.Identifier.ValueText -ceq 'Translate' -and $node.ParameterList.Parameters.Count -ne 1) {
                    throw "$file Translate must take exactly one resource key"
                }
            }
            'AttributeSyntax' {
                if ($node.Name.ToString() -notin 'DisplayName','Description') { continue }
                $literal = $node.ArgumentList.Arguments[0].Expression
                if ($literal.Token.ValueText -clike 'Property*') {
                    Assert-ResourceReference $literal.Token.ValueText 0 "$file $($node.Name)"
                    $properties++
                }
            }
            'InvocationExpressionSyntax' {
                $method = $node.Expression.ToString()
                # Quick command names and group labels are looked up in both languages by stable ID.
                if ($builtins -and $method -cin 'Add','Local') {
                    $index = if ($method -ceq 'Add') { 1 } else { 0 }
                    $literal = $node.ArgumentList.Arguments[$index].Expression
                    if ($literal.RawKind -eq [int][Microsoft.CodeAnalysis.CSharp.SyntaxKind]::StringLiteralExpression) {
                        Assert-ResourceReference $literal.Token.ValueText 0 "$file($($node.GetLocation().GetLineSpan().StartLinePosition.Line + 1))"
                        $calls++
                    }
                    continue
                }
                if ($method -cnotmatch '(^|\.)App\s*\.\s*(Translate|Format)$|^Translate$') { continue }
                $arguments = $node.ArgumentList.Arguments
                $location = "$file($($node.GetLocation().GetLineSpan().StartLinePosition.Line + 1))"
                if ($method.EndsWith('Translate') -and $arguments.Count -ne 1) {
                    throw "$location Translate must take exactly one resource key"
                }
                $literal = $arguments[0].Expression
                if ($literal.RawKind -ne [int][Microsoft.CodeAnalysis.CSharp.SyntaxKind]::StringLiteralExpression) { continue }
                Assert-ResourceReference $literal.Token.ValueText ($arguments.Count - 1) $location
                $calls++
            }
        }
    }
}
if (!$calls -or !$markup) { throw 'No static localization calls or XAML keys were checked' }
Write-Output "$($base.Count) bilingual keys, $markup XAML references, $calls C# calls and $properties property labels checked"
