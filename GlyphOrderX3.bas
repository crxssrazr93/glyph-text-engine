Attribute VB_Name = "GlyphOrderX3"
Option Explicit

' CorelDRAW X3 is a 32-bit application.
Private Declare Function OpenClipboard Lib "user32" (ByVal owner As Long) As Long
Private Declare Function CloseClipboard Lib "user32" () As Long
Private Declare Function EnumClipboardFormats Lib "user32" (ByVal format As Long) As Long
Private Declare Function GetClipboardFormatNameW Lib "user32" (ByVal format As Long, ByVal buffer As Long, ByVal capacity As Long) As Long
Private Declare Function GetClipboardData Lib "user32" (ByVal format As Long) As Long
Private Declare Function GlobalLock Lib "kernel32" (ByVal handle As Long) As Long
Private Declare Function GlobalUnlock Lib "kernel32" (ByVal handle As Long) As Long
Private Declare Function WideLength Lib "kernel32" Alias "lstrlenW" (ByVal address As Long) As Long
Private Declare Sub CopyMemory Lib "kernel32" Alias "RtlMoveMemory" (ByVal destination As Long, ByVal source As Long, ByVal count As Long)
Private Const CF_UNICODETEXT As Long = 13
Private Const SourceProperty As String = "GlyphOrderUnicodeV1"

Public Sub PasteTamilSinhala()
    Dim text As String, active As Shape, target As Shape
    Dim caret As TextRange

    On Error GoTo Failed
    If Application.Documents.Count = 0 Then
        Application.CorelScript.PasteFromClipboard
        Exit Sub
    End If
    Set active = ActiveShape
    If Not active Is Nothing Then
        If active.Type = cdrTextShape Then
            If active.Text.IsEditing Then
                Set target = active
                Set caret = active.Text.Selection
            End If
        End If
    End If
    text = Newlines(ClipboardText())
    If Len(text) = 0 Then
        Application.CorelScript.PasteFromClipboard
        Exit Sub
    End If
    RunGlyphOrder False, text, target, caret
    Exit Sub
Failed:
    MsgBox Err.Description, vbExclamation, "Glyph Order paste"
End Sub

Public Sub EditGlyphOrderText()
    Dim target As Shape, caret As TextRange
    On Error GoTo Failed
    If Application.Documents.Count > 0 Then Set target = ActiveShape
    If target Is Nothing Then
        MsgBox "Select the text object you want to edit.", vbInformation, "Glyph Order"
        Exit Sub
    End If
    If target.Type <> cdrTextShape Then
        MsgBox "Select a text object to edit.", vbInformation, "Glyph Order"
        Exit Sub
    End If
    If target.Text.IsEditing Then Set caret = target.Text.Selection
    RunGlyphOrder True, "", target, caret
    Exit Sub
Failed:
    MsgBox Err.Description, vbExclamation, "Glyph Order"
End Sub

Private Sub RunGlyphOrder(ByVal edit As Boolean, ByVal clipboard As String, ByVal target As Shape, ByVal caret As TextRange)
    Dim doc As Document, story As TextRange, current As String, saved As String
    Dim styles As Collection
    Dim request As Object, response As Object, change As Object, run As Object, ranges As Object, editRange As Object
    Dim root As Object, files As Object, shell As Object, command As String
    Dim inputPath As String, outputPath As String, helper As String, problem As String
    Dim first As Long, last As Long, offset As Long, text As String, family As String, expected As String
    Dim groupOpen As Boolean, modified As Boolean, hadTarget As Boolean, state As String
    Dim returnCode As Long, windowStyle As Long, pasteEnd As Long, runText As String
    Dim optimizePaste As Boolean

    On Error GoTo Failed
    Set doc = ActiveDocument
    hadTarget = Not target Is Nothing
    ' Reading the story can change the live selection in X3.
    If Not caret Is Nothing Then
        first = caret.Start
        last = caret.End
    End If
    If hadTarget Then
        Set story = target.Text.Story
        current = Newlines(story.WideText)
        saved = StoredSource(target)
    End If

    Set files = CreateObject("Scripting.FileSystemObject")
    helper = Environ$("LOCALAPPDATA") & "\GlyphOrder\GlyphClipboardFonts.exe"
    If Not files.FileExists(helper) Then
        If edit Then
            MsgBox "Run the Glyph Order installer to enable text editing.", vbInformation, "Glyph Order"
        Else
            If Not caret Is Nothing Then story.Range(first, last).Select
            Application.CorelScript.PasteFromClipboard
        End If
        Exit Sub
    End If

    Set request = CreateObject("Msxml2.DOMDocument.6.0")
    request.preserveWhiteSpace = True
    Set root = request.createElement("request")
    request.appendChild root
    If edit Then root.setAttribute "owner-window", CStr(Application.AppWindow.Handle)
    root.setAttribute "start", CStr(first)
    root.setAttribute "end", CStr(last)
    If Not caret Is Nothing Then root.setAttribute "editing", "true"
    root.setAttribute "format-only", "true"
    root.setAttribute "range-edits", "true"
    root.setAttribute "basic-plane", "true"
    ' X3 can fault after closing text that contains a pasted inline object.
    AddRequestText request, root, "clipboard", clipboard
    AddRequestText request, root, "current", current
    AddRequestText request, root, "source-state", saved
    If hadTarget And edit Then
        Set styles = New Collection
        AddFontRanges request, root, "existing-font", story, 0, Len(current), styles
    ElseIf hadTarget And Len(saved) = 0 Then
        AddStoryFonts request, root, "existing-font", story, Len(current)
    End If
    If Not edit And last > first Then
        Set styles = New Collection
        AddFontRanges request, root, "selection-font", story, first, last, styles
    End If

    inputPath = files.BuildPath(files.GetSpecialFolder(2).Path, files.GetTempName())
    outputPath = files.BuildPath(files.GetSpecialFolder(2).Path, files.GetTempName())
    request.Save inputPath
    command = Quote(helper) & " "
    If edit Then
        command = command & "--edit-text "
        windowStyle = 1
    Else
        command = command & "--managed-paste "
    End If
    Set shell = CreateObject("WScript.Shell")
    returnCode = shell.Run(command & Quote(inputPath) & " " & Quote(outputPath), windowStyle, True)
    If returnCode <> 0 Then Err.Raise vbObjectError + 520, "GlyphOrder", "Glyph Order could not start. Run the installer again."
    Set response = CreateObject("Msxml2.DOMDocument.6.0")
    response.async = False
    response.preserveWhiteSpace = True
    If Not response.Load(outputPath) Then Err.Raise vbObjectError + 521, "GlyphOrder", "Glyph Order did not return an edit."
    Set change = response.DocumentElement
    Select Case change.getAttribute("status")
        Case "cancel", "native"
            If Not caret Is Nothing Then
                If StrComp(Newlines(target.Text.Story.WideText), current, vbBinaryCompare) = 0 Then
                    target.Text.Story.Range(first, last).Select
                End If
            End If
            If change.getAttribute("status") = "native" Then Application.CorelScript.PasteFromClipboard
            GoTo Finished
        Case "error"
            MsgBox change.selectSingleNode("message").Text, vbInformation, "Glyph Order"
            GoTo Finished
        Case "ok"
        Case Else: Err.Raise vbObjectError + 522, "GlyphOrder", "Unexpected reply from Glyph Order."
    End Select

    If hadTarget Then
        If StrComp(Newlines(target.Text.Story.WideText), current, vbBinaryCompare) <> 0 Then
            Err.Raise vbObjectError + 523, "GlyphOrder", "The text changed while Glyph Order was open. Open the editor again."
        End If
    End If
    state = change.selectSingleNode("source-state").Text
    Set ranges = change.selectSingleNode("ranges")
    If Not ranges Is Nothing Then
        If Not hadTarget Then Err.Raise vbObjectError + 524, "GlyphOrder", "No target for the text edits."
        doc.BeginCommandGroup "Glyph Order text"
        groupOpen = True
        last = Len(current)
        For Each editRange In ranges.selectNodes("range")
            If CLng(editRange.getAttribute("end")) > last Then Err.Raise vbObjectError + 525, "GlyphOrder", "Overlapping text edits."
            ApplyRangeEdit target, editRange, styles, modified
            last = CLng(editRange.getAttribute("start"))
        Next editRange
        If Len(state) > 0 Or Len(saved) > 0 Then target.Properties(SourceProperty, 1) = state
        doc.EndCommandGroup
        groupOpen = False
        GoTo Finished
    End If
    first = CLng(change.getAttribute("start"))
    last = CLng(change.getAttribute("end"))
    For Each run In change.selectNodes("runs/run")
        text = text & Newlines(run.Text)
    Next run
    If Not hadTarget And Len(text) = 0 Then GoTo Finished
    pasteEnd = first + Len(text)
    expected = Left$(current, first) & text & Mid$(current, last + 1)

    If Not edit And Not caret Is Nothing Then
        ' Commit the text tool's editing session before starting the document undo group.
        doc.ClearSelection
        Application.ActiveTool = cdrToolPick
    End If

    If Not edit And Not Application.Optimization Then
        optimizePaste = True
        Application.Optimization = True
    End If
    doc.BeginCommandGroup "Glyph Order text"
    groupOpen = True
    If Not hadTarget Then
        Set target = doc.ActiveLayer.CreateArtisticTextWide(doc.ActivePage.CenterX, doc.ActivePage.CenterY, text)
        modified = True
        Set story = target.Text.Story
    ElseIf change.getAttribute("format-only") = "true" Then
        Set story = target.Text.Story.Range(first, last)
        modified = True
    ElseIf last > first Or Len(text) > 0 Then
        Set story = target.Text.Story.Range(first, last)
        If Len(text) = 0 Then
            story.Delete
            Set story = Nothing
        Else
            Set story = WriteGlyphText(target, story, first = last, text, current, optimizePaste, modified)
        End If
        modified = True
    End If
    If Not story Is Nothing Then
        For Each run In change.selectNodes("runs/run")
            family = run.getAttribute("font") & ""
            runText = Newlines(run.Text)
            ApplyGlyphRun story, offset, runText, family, styles, Val(run.getAttribute("style") & "")
            offset = offset + Len(runText)
        Next run
    End If
    If optimizePaste Then Application.Optimization = False
    If StrComp(Newlines(target.Text.Story.WideText), expected, vbBinaryCompare) <> 0 Then
        Err.Raise vbObjectError + 529, "GlyphOrder", "CorelDRAW could not store the pasted text without changing it."
    End If
    If Len(state) > 0 Or Len(saved) > 0 Then target.Properties(SourceProperty, 1) = state
    doc.EndCommandGroup
    groupOpen = False
    If Not hadTarget Then
        target.CreateSelection
    ElseIf Not caret Is Nothing And Len(text) > 0 Then
        If Not edit Then
            target.CreateSelection
            target.Text.BeginEdit
        End If
        ' X3 can change the live selection while applying fonts or ending the undo group.
        ' Restore the caret from the original story offset once the paste is complete.
        Set story = target.Text.Story.Range(pasteEnd, pasteEnd)
        story.Select
    End If
    GoTo Finished

Failed:
    problem = Err.Description
    On Error Resume Next
    If optimizePaste Then Application.Optimization = False
    If groupOpen Then
        If Not RollBackGlyphEdit(doc, modified) Then
            problem = problem & vbCrLf & "CorelDRAW could not undo the edit. Review the drawing before saving."
        End If
    End If
    MsgBox problem, vbExclamation, "Glyph Order"
Finished:
    On Error Resume Next
    If optimizePaste Then ActiveWindow.Refresh
    If Len(inputPath) > 0 Then
        If files.FileExists(inputPath) Then files.DeleteFile inputPath, True
    End If
    If Len(outputPath) > 0 Then
        If files.FileExists(outputPath) Then files.DeleteFile outputPath, True
    End If
End Sub

Private Function RollBackGlyphEdit(ByVal doc As Document, ByVal modified As Boolean) As Boolean
    On Error GoTo Failed
    doc.EndCommandGroup
    If modified Then doc.Undo
    RollBackGlyphEdit = True
Failed:
End Function

Private Function WriteGlyphText(ByVal target As Shape, ByVal span As TextRange, ByVal atCaret As Boolean, _
                                ByVal text As String, ByVal original As String, ByVal optimizePaste As Boolean, _
                                ByRef modified As Boolean) As TextRange
    Dim failure As Long, problem As String, first As Long, last As Long
    first = span.Start
    last = span.End
    On Error GoTo RetryWithoutOptimization
    If atCaret Then
        Set WriteGlyphText = span.InsertAfterWide(text)
    Else
        Set WriteGlyphText = span.ReplaceWide(text)
    End If
    Exit Function

RetryWithoutOptimization:
    failure = Err.Number
    problem = Err.Description
    Resume CheckBeforeRetry

CheckBeforeRetry:
    On Error GoTo 0
    modified = StrComp(Newlines(target.Text.Story.WideText), original, vbBinaryCompare) <> 0
    If modified Or Not optimizePaste Then Err.Raise failure, "GlyphOrder", problem
    Application.Optimization = False
    Set span = target.Text.Story.Range(first, last)
    Set WriteGlyphText = span.ReplaceWide(text)
End Function

Private Sub ApplyRangeEdit(ByVal target As Shape, ByVal change As Object, ByVal styles As Collection, ByRef modified As Boolean)
    Dim first As Long, last As Long, offset As Long
    Dim text As String, family As String, runText As String, node As Object, range As TextRange

    first = CLng(change.getAttribute("start"))
    last = CLng(change.getAttribute("end"))
    If first < 0 Or last < first Then Err.Raise vbObjectError + 526, "GlyphOrder", "Invalid text edit."
    Set range = target.Text.Story.Range(first, last)
    For Each node In change.selectNodes("runs/run")
        text = text & Newlines(node.Text)
    Next node
    If change.getAttribute("format-only") = "true" Then
        If Len(text) <> last - first Then Err.Raise vbObjectError + 527, "GlyphOrder", "Invalid formatting range."
    ElseIf Len(text) > 0 Then
        Set range = range.ReplaceWide(text)
        modified = True
    Else
        If last > first Then
            range.Delete
            modified = True
        End If
        Exit Sub
    End If
    For Each node In change.selectNodes("runs/run")
        family = node.getAttribute("font") & ""
        runText = Newlines(node.Text)
        If Len(family) > 0 And Len(runText) > 0 Then modified = True
        ApplyGlyphRun range, offset, runText, family, styles, Val(node.getAttribute("style") & "")
        offset = offset + Len(runText)
    Next node
End Sub

Private Sub ApplyGlyphRun(ByVal baseRange As TextRange, ByVal offset As Long, ByVal text As String, _
                          ByVal family As String, ByVal styles As Collection, ByVal styleIndex As Long)
    Dim paragraph As Variant, length As Long, span As TextRange
    If Len(text) = 0 Or (Len(family) = 0 And styleIndex = 0) Then Exit Sub
    ' Never let a character-format operation carry script settings into the next paragraph.
    For Each paragraph In Split(text, vbCr)
        length = Len(paragraph)
        If length > 0 Then
            Set span = baseRange.Range(offset, offset + length)
            If Len(family) > 0 Then span.Font = family
            ApplyTextStyle span, styles, styleIndex
        End If
        offset = offset + length + 1
    Next paragraph
End Sub

Private Sub AddFontRanges(ByVal request As Object, ByVal root As Object, ByVal key As String, _
                          ByVal story As TextRange, ByVal first As Long, ByVal last As Long, _
                          ByVal styles As Collection)
    Dim family As String, nextFamily As String, position As Long, start As Long
    Dim signature As String, nextSignature As String, style As Long
    Dim seen As Object, character As TextRange, bandFill As Fill, changed As Boolean
    If last <= first Then Exit Sub
    Set seen = CreateObject("Scripting.Dictionary")
    start = first
    For position = first To last - 1
        Set character = story.Range(position, position + 1)
        nextFamily = character.Font
        If Not styles Is Nothing Then nextSignature = TextStyleSignature(character)
        changed = position = first Or StrComp(nextFamily, family, vbTextCompare) <> 0 Or nextSignature <> signature
        If Not changed And Not styles Is Nothing Then
            changed = Not character.Fill.CompareWith(bandFill)
        End If
        If changed Then
            If position > first Then AppendFontRange request, root, key, seen, start, position, family, style
            start = position
            family = nextFamily
            signature = nextSignature
            If Not styles Is Nothing Then
                Set bandFill = character.Fill.GetCopy
                styles.Add Array(character.Size, character.Bold, character.Italic, character.Underline, _
                                 character.Strikethru, bandFill)
                style = styles.Count
            End If
        End If
    Next position
    AppendFontRange request, root, key, seen, start, last, family, style
End Sub

Private Function TextStyleSignature(ByVal character As TextRange) As String
    TextStyleSignature = CStr(character.Size) & "|" & CStr(character.Bold) & "|" & CStr(character.Italic) & "|" & _
                         CStr(character.Underline) & "|" & CStr(character.Strikethru)
End Function

Private Sub ApplyTextStyle(ByVal span As TextRange, ByVal styles As Collection, ByVal index As Long)
    Dim values As Variant
    If styles Is Nothing Or index < 1 Then Exit Sub
    If index > styles.Count Then Err.Raise vbObjectError + 528, "GlyphOrder", "Invalid text style."
    values = styles(index)
    span.Size = values(0)
    span.Bold = values(1)
    span.Italic = values(2)
    span.Underline = values(3)
    span.Strikethru = values(4)
    span.Fill.CopyAssign values(5)
End Sub

Private Sub AppendFontRange(ByVal request As Object, ByVal root As Object, ByVal key As String, _
                             ByVal seen As Object, ByVal first As Long, ByVal last As Long, ByVal family As String, _
                             ByVal style As Long)
    Dim node As Object
    Set node = request.createElement("font-range")
    node.setAttribute "start", CStr(first)
    node.setAttribute "end", CStr(last)
    If style > 0 Then node.setAttribute "style", CStr(style)
    node.appendChild request.createTextNode(family)
    root.appendChild node
    If Len(family) > 0 And Not seen.Exists(family) Then
        seen.Add family, True
        AddRequestText request, root, key, family
    End If
End Sub

Private Sub AddRequestText(ByVal request As Object, ByVal root As Object, ByVal key As String, ByVal value As String)
    Dim node As Object
    Set node = request.createElement(key)
    node.appendChild request.createTextNode(value)
    root.appendChild node
End Sub

Private Sub AddStoryFonts(ByVal request As Object, ByVal root As Object, ByVal key As String, ByVal story As TextRange, ByVal length As Long)
    Dim family As String, position As Long, seen As Object
    family = story.Font
    If Len(family) > 0 Then
        AddRequestText request, root, key, family
        Exit Sub
    End If
    Set seen = CreateObject("Scripting.Dictionary")
    For position = 0 To length - 1
        family = story.Range(position, position + 1).Font
        If Len(family) > 0 And Not seen.Exists(family) Then
            seen.Add family, True
            AddRequestText request, root, key, family
        End If
    Next position
End Sub

Private Function StoredSource(ByVal target As Shape) As String
    On Error Resume Next
    StoredSource = target.Properties(SourceProperty, 1) & ""
End Function

Private Function Newlines(ByVal value As String) As String
    Newlines = Replace(Replace(value, vbCrLf, vbCr), vbLf, vbCr)
End Function

Private Function Quote(ByVal path As String) As String
    Quote = Chr$(34) & path & Chr$(34)
End Function

Private Function ClipboardText() As String
    Dim handle As Long, address As Long, length As Long, result As String
    Dim number As Long, problem As String
    If OpenClipboard(0) = 0 Then
        Err.Raise vbObjectError + 513, "GlyphOrderX3", "The clipboard is busy. Try again."
    End If
    On Error GoTo Failed
    ' Native Corel objects can also supply a text representation.
    Dim formatId As Long, formatName As String, count As Long
    formatId = EnumClipboardFormats(0)
    Do While formatId <> 0
        If formatId >= &HC000& Then
            formatName = String$(256, vbNullChar)
            count = GetClipboardFormatNameW(formatId, StrPtr(formatName), 256)
            formatName = Left$(formatName, count)
            If InStr(1, formatName, "CorelDRAW", vbTextCompare) > 0 Then GoTo CleanUp
        End If
        formatId = EnumClipboardFormats(formatId)
    Loop
    handle = GetClipboardData(CF_UNICODETEXT)
    If handle <> 0 Then
        address = GlobalLock(handle)
        If address = 0 Then Err.Raise vbObjectError + 514, "GlyphOrderX3", "Could not read clipboard text."
        length = WideLength(address)
        If length > 0 Then
            result = String$(length, vbNullChar)
            CopyMemory StrPtr(result), address, length * 2
        End If
    End If
    ClipboardText = result
CleanUp:
    If address <> 0 Then GlobalUnlock handle
    CloseClipboard
    If number <> 0 Then Err.Raise number, "GlyphOrderX3", problem
    Exit Function
Failed:
    number = Err.Number
    problem = Err.Description
    Resume CleanUp
End Function


Public Sub PublishGlyphOrderPDF()
    Dim doc As Document, files As Object, outputPath As String
    On Error GoTo Failed
    If Application.Documents.Count = 0 Then Exit Sub
    Set doc = ActiveDocument
    If Len(doc.FilePath) = 0 Then
        MsgBox "Save the drawing as a CDR file before publishing a Glyph Order PDF.", vbInformation, "Glyph Order PDF"
        Exit Sub
    End If
    Set files = CreateObject("Scripting.FileSystemObject")
    outputPath = Application.CorelScriptTools.GetFileBox( _
        "PDF documents (*.pdf)|*.pdf", "Publish Glyph Order PDF", 1, _
        files.BuildPath(doc.FilePath, files.GetBaseName(doc.FileName) & ".pdf"), "pdf", doc.FilePath)
    If Len(outputPath) = 0 Then Exit Sub
    If StrComp(files.GetExtensionName(outputPath), "pdf", vbTextCompare) <> 0 Then
        MsgBox "Choose a filename ending in .pdf.", vbInformation, "Glyph Order PDF"
        Exit Sub
    End If
    PublishPdfCopy outputPath
    Exit Sub
Failed:
    MsgBox Err.Description, vbExclamation, "Glyph Order PDF"
End Sub

' Entry point for batch workflows with an explicit output path.
Public Function PublishGlyphOrderPDFTo(ByVal destination As Variant) As Variant
    Dim files As Object, outputPath As String
    On Error GoTo Failed
    Set files = CreateObject("Scripting.FileSystemObject")
    outputPath = CStr(destination)
    If files.FileExists(outputPath) Then
        PublishGlyphOrderPDFTo = "The PDF already exists."
        Exit Function
    End If
    PublishPdfCopy outputPath
    PublishGlyphOrderPDFTo = "ok"
    Exit Function
Failed:
    PublishGlyphOrderPDFTo = Err.Description
    Err.Clear
End Function

Private Sub PublishPdfCopy(ByVal outputPath As String)
    Dim source As Document, clone As Document, page As Page, originalTool As cdrTools
    Dim files As Object, shell As Object, request As Object, root As Object, response As Object, art As Object
    Dim sourcePath As String, work As String, inputPath As String, resultPath As String, staged As String, helper As String
    Dim targets As New Collection, allStyles As New Collection, replaced As New Collection, number As Long, problem As String, preserveExisting As Boolean, stage As String

    On Error GoTo Failed
    If Len(outputPath) = 0 Or Application.Documents.Count = 0 Then Exit Sub
    Set source = ActiveDocument
    originalTool = Application.ActiveTool
    helper = PdfHelperPath()
    Set files = CreateObject("Scripting.FileSystemObject")
    Set shell = CreateObject("WScript.Shell")
    If Len(source.FilePath) = 0 Then Err.Raise vbObjectError + 542, "GlyphOrder", "Save the drawing as CDR before exporting."
    sourcePath = source.FullFileName
    If StrComp(files.GetExtensionName(sourcePath), "cdr", vbTextCompare) <> 0 Then
        Err.Raise vbObjectError + 542, "GlyphOrder", "Save the drawing as CDR before exporting."
    End If
    If source.Dirty Then
        If MsgBox("Save the current drawing before creating its PDF?", vbYesNo + vbQuestion + vbDefaultButton2, "Glyph Order PDF") <> vbYes Then Exit Sub
        source.Save
        If source.Dirty Then Err.Raise vbObjectError + 543, "GlyphOrder", "Save the current drawing before exporting."
    End If
    preserveExisting = files.FileExists(outputPath)
    work = files.BuildPath(files.GetSpecialFolder(2).Path, files.GetTempName())
    files.CreateFolder work
    inputPath = files.BuildPath(work, "print.xml")
    resultPath = files.BuildPath(work, "outlines.xml")
    staged = files.BuildPath(files.GetParentFolderName(outputPath), files.GetTempName() & ".pdf")
    stage = "Opening a temporary drawing"
    files.CopyFile sourcePath, files.BuildPath(work, "print.cdr"), False
    Set clone = Application.OpenDocument(files.BuildPath(work, "print.cdr"))
    clone.Activate
    Set request = CreateObject("Msxml2.DOMDocument.6.0")
    request.preserveWhiteSpace = True
    Set root = request.createElement("print")
    request.appendChild root
    stage = "Reading text from the drawing"
    For Each page In clone.Pages
        page.Activate
        Application.Refresh
        CollectPdfText clone, page.Shapes, page.Index, request, root, targets, allStyles
    Next page
    If targets.Count > 0 Then
        stage = "Laying out mixed-direction text"
        request.Save inputPath
        If shell.Run(Quote(helper) & " --pdf-outline " & Quote(inputPath) & " " & Quote(resultPath), 0, True) <> 0 Then
            Err.Raise vbObjectError + 544, "GlyphOrder", "The Windows text layout helper could not start."
        End If
        Set response = ReadPdfResponse(resultPath)
        If response.getAttribute("status") = "error" Then
            Err.Raise vbObjectError + 545, "GlyphOrder", response.selectSingleNode("message").Text
        End If
        stage = "Replacing text with print outlines"
        For Each art In response.selectNodes("art")
            number = CLng(art.getAttribute("id"))
            ReplacePdfText clone, targets(number), allStyles(number), art
            replaced.Add targets(number)
        Next art
        Dim oldText As Shape
        For Each oldText In replaced
            oldText.Locked = False
            oldText.Delete
        Next oldText
    End If
    stage = "Exporting the PDF"
    clone.PDFSettings.PublishRange = 0
    clone.PublishToPDF staged
    If Not files.FileExists(staged) Then Err.Raise vbObjectError + 546, "GlyphOrder", "CorelDRAW did not create a PDF."
    If files.GetFile(staged).Size = 0 Then Err.Raise vbObjectError + 546, "GlyphOrder", "CorelDRAW created an empty PDF file."
    stage = "Saving the PDF"
    Dim commit As String
    commit = " --commit-new-pdf "
    If preserveExisting Then commit = " --replace-pdf "
    If shell.Run(Quote(helper) & commit & Quote(staged) & " " & Quote(outputPath), 0, True) <> 0 Then
        Err.Raise vbObjectError + 547, "GlyphOrder", "The PDF could not be saved. Close any existing PDF and try again."
    End If
    GoTo Finished
Failed:
    number = Err.Number
    problem = Err.Description
    If Len(stage) > 0 Then problem = stage & vbCrLf & problem
    Resume Finished
Finished:
    On Error Resume Next
    ' Release views of the temporary drawing before X3 destroys it.
    Set oldText = Nothing
    Set page = Nothing
    Set targets = Nothing
    Set replaced = Nothing
    Set allStyles = Nothing
    If Not source Is Nothing Then source.Activate
    If Not clone Is Nothing Then
        clone.ClearSelection
        clone.Dirty = False
        clone.Close
        Set clone = Nothing
    End If
    If Not source Is Nothing Then Application.ActiveTool = originalTool
    If Len(staged) > 0 Then
        If files.FileExists(staged) Then files.DeleteFile staged, True
    End If
    If Len(work) > 0 Then
        If files.FolderExists(work) Then files.DeleteFolder work, True
    End If
    Err.Clear
    On Error GoTo 0
    If Len(problem) > 0 Then Err.Raise number, "Glyph Order PDF", problem
End Sub

Private Function PdfHelperPath() As String
    Dim files As Object
    Set files = CreateObject("Scripting.FileSystemObject")
    PdfHelperPath = Environ$("LOCALAPPDATA") & "\GlyphOrder\GlyphClipboardFonts.exe"
    If Not files.FileExists(PdfHelperPath) Then
        Err.Raise vbObjectError + 548, "GlyphOrder", "Install Glyph Order before publishing a PDF."
    End If
End Function

Private Function ReadPdfResponse(ByVal path As String) As Object
    Dim xml As Object
    Set xml = CreateObject("Msxml2.DOMDocument.6.0")
    xml.async = False
    xml.preserveWhiteSpace = True
    If Not xml.Load(path) Then Err.Raise vbObjectError + 549, "GlyphOrder", "The PDF helper did not return a valid response."
    Set ReadPdfResponse = xml.DocumentElement
End Function

Private Sub CollectPdfText(ByVal doc As Document, ByVal shapes As Shapes, ByVal pageIndex As Long, _
                           ByVal request As Object, ByVal root As Object, ByVal targets As Collection, _
                           ByVal allStyles As Collection)
    Dim shape As Shape, pending As New Collection, textShapes As New Collection, children As ShapeRange
    Dim member As Shape, index As Long
    doc.ClearSelection
    Application.ActiveTool = cdrToolPick
    For Each shape In shapes
        If shape.Layer.Visible And shape.Layer.Printable Then pending.Add shape
    Next shape
    index = 1
    Do While index <= pending.Count
        Set shape = pending(index)
        index = index + 1
        If shape.Type = cdrGroupShape Then
            If PdfGroupNeedsLayout(shape.Shapes) Then
                ' CorelDRAW retains the children and their page positions.
                shape.Layer.Editable = True
                shape.Locked = False
                shape.CreateSelection
                Set children = shape.UngroupEx
                For Each member In children
                    pending.Add member
                Next member
            End If
        ElseIf shape.Type = cdrTextShape Then
            textShapes.Add shape
        End If
    Loop
    For Each shape In textShapes
        AddPdfText doc, shape, pageIndex, request, root, targets, allStyles
    Next shape
    doc.ClearSelection
    Application.ActiveTool = cdrToolPick
End Sub

Private Function PdfGroupNeedsLayout(ByVal shapes As Shapes) As Boolean
    Dim shape As Shape
    For Each shape In shapes
        If shape.Type = cdrGroupShape Then
            If PdfGroupNeedsLayout(shape.Shapes) Then PdfGroupNeedsLayout = True
        ElseIf shape.Type = cdrTextShape Then
            If PdfRtlCandidate(Newlines(shape.Text.Story.WideText)) Then PdfGroupNeedsLayout = True
        End If
        If PdfGroupNeedsLayout Then Exit Function
    Next shape
End Function

Private Sub AddPdfText(ByVal doc As Document, ByVal shape As Shape, ByVal pageIndex As Long, _
                       ByVal request As Object, ByVal root As Object, ByVal targets As Collection, _
                       ByVal allStyles As Collection)
    Dim story As TextRange, frame As TextRange, value As String, whole As String, item As Object, styles As Collection
    Dim linked As Boolean, width As Double, first As Long
    Dim nativeFrame As TextFrame, frameIndex As Long
    Set story = shape.Text.Story
    Set frame = story
    whole = Newlines(story.WideText)
    If Not PdfRtlCandidate(whole) Then Exit Sub
    If Not shape.Text.IsArtisticText Then
        linked = shape.Text.Frames.Count > 1
        width = shape.SizeWidth / doc.ToUnits(1# / 96#, cdrInch)
        If linked Then
            Set frame = Nothing
            For frameIndex = 1 To shape.Text.Frames.Count
                Set nativeFrame = shape.Text.Frames(frameIndex)
                If nativeFrame.FrameShape.StaticID = shape.StaticID Then
                    Set frame = nativeFrame.Range
                    If frame Is Nothing Then
                        shape.CreateSelection
                        shape.Text.BeginEdit
                        Set frame = nativeFrame.Range
                    End If
                    Exit For
                End If
            Next frameIndex
            If frame Is Nothing Then Err.Raise vbObjectError + 551, "GlyphOrder", "Could not find the original text frame."
            first = frame.Start
        End If
    End If
    value = Newlines(frame.WideText)
    If Len(value) = 0 Then Exit Sub
    Set item = request.createElement("object")
    targets.Add shape
    Set styles = New Collection
    allStyles.Add styles
    item.setAttribute "id", CStr(targets.Count)
    item.setAttribute "page", CStr(pageIndex)
    item.setAttribute "width", Trim$(Str$(width))
    If width > 0 Then AddPdfAlignments request, item, story, first, value
    If linked Then
        item.setAttribute "linked", "true"
        item.setAttribute "offset", CStr(first)
        AddRequestText request, item, "story", whole
    End If
    root.appendChild item
    AddRequestText request, item, "text", value
    AddRequestText request, item, "source-state", StoredSource(shape)
    PdfTextStyles request, item, story, first, Len(value), styles
End Sub

Private Sub AddPdfAlignments(ByVal request As Object, ByVal item As Object, ByVal story As TextRange, _
                             ByVal first As Long, ByVal value As String)
    Dim paragraph As Variant, position As Long, sample As TextRange, alignment As String
    position = first
    For Each paragraph In Split(value, vbCr)
        Set sample = story.Range(position, position)
        alignment = "left"
        Select Case sample.Alignment
            Case cdrCenterAlignment: alignment = "center"
            Case cdrRightAlignment: alignment = "right"
            Case cdrFullJustifyAlignment, cdrForceJustifyAlignment: alignment = "justify"
        End Select
        AddRequestText request, item, "alignment", alignment
        position = position + Len(paragraph) + 1
    Next paragraph
End Sub

Private Function PdfRtlCandidate(ByVal text As String) As Boolean
    Dim i As Long, code As Long
    If InStr(1, text, "[U+", vbBinaryCompare) > 0 Then PdfRtlCandidate = True: Exit Function
    For i = 1 To Len(text)
        code = AscW(Mid$(text, i, 1)) And &HFFFF&
        If (code >= &H590 And code <= &H8FF) Or (code >= &HFB1D& And code <= &HFEFC&) Then
            PdfRtlCandidate = True
            Exit Function
        End If
    Next i
End Function

Private Sub PdfTextStyles(ByVal request As Object, ByVal item As Object, ByVal story As TextRange, _
                          ByVal first As Long, ByVal count As Long, ByVal styles As Collection)
    Dim position As Long, start As Long, touched As Boolean, sample As TextRange, node As Object
    Dim signature As String, nextSignature As String, fill As Fill, outline As Outline
    For position = 0 To count - 1
        Set sample = story.Range(first + position, first + position + 1)
        nextSignature = sample.Font & "|" & TextStyleSignature(sample)
        touched = position = 0 Or signature <> nextSignature
        If Not touched Then
            touched = Not sample.Fill.CompareWith(fill) Or Not sample.Outline.CompareWith(outline)
        End If
        If touched Then
            If Not node Is Nothing Then node.setAttribute "end", CStr(position)
            signature = nextSignature
            Set fill = sample.Fill.GetCopy
            Set outline = sample.Outline.GetCopy
            styles.Add Array(fill, outline)
            Set node = request.createElement("style")
            node.setAttribute "start", CStr(position)
            node.setAttribute "font", sample.Font
            node.setAttribute "size", Trim$(Str$(sample.Size))
            If sample.Bold Then node.setAttribute "bold", "true"
            If sample.Italic Then node.setAttribute "italic", "true"
            If sample.Underline <> cdrNoFontLine Then node.setAttribute "underline", "true"
            If sample.Strikethru <> cdrNoFontLine Then node.setAttribute "strike", "true"
            item.appendChild node
        End If
    Next position
    If Not node Is Nothing Then node.setAttribute "end", CStr(count)
End Sub

Private Sub ReplacePdfText(ByVal doc As Document, ByVal source As Shape, ByVal styles As Collection, ByVal art As Object)
    Dim x As Double, y As Double, width As Double, height As Double, unitScale As Double, angle As Double, pivotX As Double, pivotY As Double
    Dim ink As Object, outlineCurve As Curve, replacement As Shape
    Dim values As Variant, layer As Layer, hasInk As Boolean
    Set layer = source.Layer
    layer.Editable = True
    source.Locked = False
    angle = source.RotationAngle
    If Abs(angle) > 0.001 Then
        pivotX = source.RotationCenterX
        pivotY = source.RotationCenterY
        source.RotateEx -angle, pivotX, pivotY
    End If
    source.GetBoundingBox x, y, width, height
    unitScale = doc.ToUnits(1# / 96#, cdrInch)
    If source.Text.IsArtisticText And art.getAttribute("rtl") = "true" Then
        x = x + width - Val(art.getAttribute("width")) * unitScale
    End If
    If Not source.Text.IsArtisticText Then x = x + Val(art.getAttribute("left")) * unitScale
    y = y + height
    layer.Activate
    For Each ink In art.selectNodes("ink")
        Set outlineCurve = MakePdfCurve(doc, ink, x, y, unitScale)
        If outlineCurve.SubPaths.Count > 0 Then
            Set replacement = layer.CreateCurve(outlineCurve)
            values = styles(CLng(ink.getAttribute("style")))
            replacement.Fill.CopyAssign values(0)
            replacement.Outline.CopyAssign values(1)
            If Abs(angle) > 0.001 Then replacement.RotateEx angle, pivotX, pivotY
            replacement.OrderFrontOf source
            hasInk = True
        End If
    Next ink
    If Not hasInk Then Err.Raise vbObjectError + 550, "GlyphOrder", "A mixed-direction text object produced no printable artwork."
    If Abs(angle) > 0.001 Then source.RotateEx angle, pivotX, pivotY
End Sub

Private Function MakePdfCurve(ByVal doc As Document, ByVal ink As Object, ByVal x As Double, _
                              ByVal y As Double, ByVal unitScale As Double) As Curve
    Dim figure As Object, vertex As Object, outlineCurve As Curve, contour As SubPath
    Set outlineCurve = doc.CreateCurve
    For Each figure In ink.selectNodes("figure")
        Set contour = outlineCurve.CreateSubPath(x + Val(figure.getAttribute("x")) * unitScale, y - Val(figure.getAttribute("y")) * unitScale)
        For Each vertex In figure.ChildNodes
            If vertex.nodeName = "curve" Then
                contour.AppendCurveSegment2 x + Val(vertex.getAttribute("x")) * unitScale, y - Val(vertex.getAttribute("y")) * unitScale, _
                    x + Val(vertex.getAttribute("x1")) * unitScale, y - Val(vertex.getAttribute("y1")) * unitScale, _
                    x + Val(vertex.getAttribute("x2")) * unitScale, y - Val(vertex.getAttribute("y2")) * unitScale
            Else
                contour.AppendLineSegment x + Val(vertex.getAttribute("x")) * unitScale, y - Val(vertex.getAttribute("y")) * unitScale
            End If
        Next vertex
        contour.Closed = figure.getAttribute("closed") = "true"
    Next figure
    Set MakePdfCurve = outlineCurve
End Function
