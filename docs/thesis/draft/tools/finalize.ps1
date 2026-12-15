# Opens the generated docx in Word, fills in the table of contents, saves it and exports a PDF.
$docx = (Resolve-Path (Join-Path $PSScriptRoot "..\thesis-draft.docx")).Path
$pdf = [IO.Path]::ChangeExtension($docx, ".pdf")
$word = New-Object -ComObject Word.Application
$word.Visible = $false
$word.DisplayAlerts = 0
try {
    $doc = $word.Documents.Open($docx)
    $doc.Fields.Update() | Out-Null
    foreach ($toc in $doc.TablesOfContents) { $toc.Update() }
    $doc.Repaginate()
    foreach ($toc in $doc.TablesOfContents) { $toc.UpdatePageNumbers() }
    $doc.Save()
    $doc.SaveAs2([ref]$pdf, [ref]17)   # ExportAsFixedFormat can fail here without an error
    Write-Output "pages: $($doc.ComputeStatistics(2))"
    $doc.Close([ref]0)
} finally {
    $word.Quit()
    [Runtime.InteropServices.Marshal]::ReleaseComObject($word) | Out-Null
}
Write-Output "pdf: $pdf"
