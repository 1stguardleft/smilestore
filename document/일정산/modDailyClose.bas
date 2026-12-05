Attribute VB_Name = "modDailyClose"
Option Explicit

' =====================================================================
'  일정산 자동 대사 : 판매박사 전표  vs  세븐일레븐 파트너포탈 입고/반품
'  사용법 : 이 파일과 같은 폴더의 [넣는곳] 폴더에 두 파일을 넣고
'           [일정산 시작] 버튼을 누릅니다.
' =====================================================================

Private Const INBOX_NAME As String = "넣는곳"
Private Const DONE_NAME As String = "완료"
Private Const TITLE As String = "일정산"

Private fso As Object

' ---------------------------------------------------------------------
'  버튼 : 일정산 시작
' ---------------------------------------------------------------------
Public Sub RunDailyClose()
    Dim basePath As String, inbox As String, doneRoot As String
    Dim f As Object, d As Variant, kind As String
    Dim panData As Variant, panCount As Long, panFile As String
    Dim sevDatas As New Collection, sevNames As New Collection
    Dim allPaths As New Collection, unknownList As String
    Dim fileCount As Long, panList As String

    On Error GoTo EH
    Set fso = CreateObject("Scripting.FileSystemObject")

    ' ---- 0. 폴더 준비 ----
    If Not PrepareFolders(basePath, inbox, doneRoot) Then Exit Sub

    Application.ScreenUpdating = False
    Application.DisplayAlerts = False
    Application.StatusBar = "일정산: 파일을 읽는 중..."

    ' ---- 1. 넣는곳 폴더의 파일을 읽고 종류 판별 ----
    For Each f In fso.GetFolder(inbox).Files
        If IsExcelFile(f.Name) Then
            fileCount = fileCount + 1
            d = ReadSheet(f.Path)
            kind = DetectKind(d)
            If kind = "PAN" Then
                panCount = panCount + 1
                panData = d
                panFile = f.Name
                panList = panList & vbLf & "  - " & f.Name
                allPaths.Add f.Path
            ElseIf kind = "SEV" Then
                sevDatas.Add d
                sevNames.Add f.Name
                allPaths.Add f.Path
            Else
                unknownList = unknownList & vbLf & "  - " & f.Name
            End If
        End If
    Next f

    RestoreApp

    ' ---- 2. 넣은 파일 점검 ----
    If fileCount = 0 Then
        MsgBox "[넣는곳] 폴더가 비어 있습니다." & vbLf & vbLf & _
               "판매박사 파일과 세븐일레븐 파일을 넣은 뒤 다시 눌러 주세요." & vbLf & _
               "(확인을 누르면 폴더가 열립니다)", vbInformation, TITLE
        OpenFolder inbox
        Exit Sub
    End If
    If unknownList <> "" Then
        MsgBox "어떤 파일인지 알 수 없는 파일이 있습니다." & unknownList & vbLf & vbLf & _
               "판매박사 전표 목록 / 세븐일레븐 입고·반품 파일만 넣어 주세요." & vbLf & _
               "위 파일을 [넣는곳] 폴더에서 빼고 다시 눌러 주세요.", vbExclamation, TITLE
        OpenFolder inbox
        Exit Sub
    End If
    If panCount = 0 Then
        MsgBox "판매박사 파일이 없습니다." & vbLf & _
               "판매박사에서 전표 목록을 엑셀로 받아 [넣는곳] 폴더에 넣어 주세요.", vbExclamation, TITLE
        OpenFolder inbox
        Exit Sub
    End If
    If panCount > 1 Then
        MsgBox "판매박사 파일이 " & panCount & "개 있습니다." & panList & vbLf & vbLf & _
               "이번에 맞출 날짜의 판매박사 파일 1개만 남기고" & vbLf & _
               "이전 날짜 파일은 [넣는곳] 폴더에서 지워 주세요.", vbExclamation, TITLE
        OpenFolder inbox
        Exit Sub
    End If
    If sevDatas.Count = 0 Then
        MsgBox "세븐일레븐 파일이 없습니다." & vbLf & _
               "파트너포탈에서 입고/반품 내역을 엑셀로 받아 [넣는곳] 폴더에 넣어 주세요.", vbExclamation, TITLE
        OpenFolder inbox
        Exit Sub
    End If

    ' ---- 3. 대사 ----
    BuildResult panData, panFile, sevDatas, sevNames, allPaths, doneRoot
    Exit Sub

EH:
    Dim errMsg As String, w As Workbook
    errMsg = Err.Description
    On Error Resume Next
    For Each w In Workbooks
        If inbox <> "" And InStr(1, w.FullName, inbox, vbTextCompare) = 1 Then w.Close SaveChanges:=False
    Next w
    RestoreApp
    MsgBox "작업 중 오류가 발생했습니다." & vbLf & vbLf & errMsg & vbLf & vbLf & _
           "넣은 파일이 엑셀에서 열려 있다면 닫고 다시 눌러 주세요.", vbCritical, TITLE
End Sub

' ---------------------------------------------------------------------
'  버튼 : 넣는곳 / 완료 폴더 열기
' ---------------------------------------------------------------------
Public Sub OpenInbox()
    Dim b As String, i As String, dn As String
    Set fso = CreateObject("Scripting.FileSystemObject")
    If PrepareFolders(b, i, dn) Then OpenFolder i
End Sub

Public Sub OpenDone()
    Dim b As String, i As String, dn As String
    Set fso = CreateObject("Scripting.FileSystemObject")
    If PrepareFolders(b, i, dn) Then OpenFolder dn
End Sub

' ---------------------------------------------------------------------
'  대사 본체
' ---------------------------------------------------------------------
Private Sub BuildResult(panData As Variant, ByVal panFile As String, sevDatas As Collection, _
                        sevNames As Collection, allPaths As Collection, ByVal doneRoot As String)
    Dim panAmt As Object, panName As Object, dates As Object
    Dim sevAmt As Object, sevQty As Object, sevAdj As Object, sevCnt As Object, sevName As Object
    Dim other As Object, otherDates As Object, allKeys As Object
    Dim cName As Long, colDate As Long, cAmt As Long, cVendor As Long
    Dim r As Long, i As Long, n As Long
    Dim nm As String, code As String, kind As String, kk As String, dk As Long
    Dim closeDate As Long, amt As Double, msg As String, k As Variant

    Set panAmt = CreateObject("Scripting.Dictionary")
    Set panName = CreateObject("Scripting.Dictionary")
    Set dates = CreateObject("Scripting.Dictionary")

    ' ---- 판매박사 읽기 ----
    cName = FindCol(panData, 1, "상호명/고객")
    colDate = FindCol(panData, 1, "거래날짜")
    cAmt = FindCol(panData, 1, "거래금액")
    cVendor = FindCol(panData, 1, "업체구분")
    If colDate = 0 Then
        MsgBox "판매박사 파일에서 [거래날짜] 열을 찾지 못했습니다.", vbExclamation, TITLE
        Exit Sub
    End If

    For r = 2 To UBound(panData, 1)
        nm = Trim(CellStr(panData(r, cName)))
        If nm <> "" Then
            If IncludeVendor(panData, r, cVendor) Then
                dk = DateKey(panData(r, colDate))
                If dk > 0 Then dates(dk) = dates(dk) + 1
            End If
        End If
    Next r

    If dates.Count = 0 Then
        MsgBox "판매박사 파일에 세븐일레븐 전표가 없습니다.", vbExclamation, TITLE
        Exit Sub
    End If
    If dates.Count > 1 Then
        msg = ""
        For Each k In dates.Keys
            msg = msg & vbLf & "  - " & DateText(CLng(k)) & " : " & dates(k) & "건"
        Next k
        MsgBox "판매박사 파일에 날짜가 여러 개 섞여 있습니다." & msg & vbLf & vbLf & _
               "하루치 전표만 조회해서 다시 받아 주세요.", vbExclamation, TITLE
        Exit Sub
    End If
    closeDate = CLng(dates.Keys()(0))

    For r = 2 To UBound(panData, 1)
        nm = Trim(CellStr(panData(r, cName)))
        If nm <> "" Then
            If IncludeVendor(panData, r, cVendor) Then
                SplitStore nm, code, nm
                amt = Num(panData(r, cAmt))
                If amt < 0 Then kind = "반품" Else kind = "입고"
                kk = code & "|" & kind
                panAmt(kk) = panAmt(kk) + amt
                If Not panName.Exists(code) Then panName(code) = nm
            End If
        End If
    Next r

    ' ---- 세븐일레븐 읽기 ----
    Set sevAmt = CreateObject("Scripting.Dictionary")
    Set sevQty = CreateObject("Scripting.Dictionary")
    Set sevAdj = CreateObject("Scripting.Dictionary")
    Set sevCnt = CreateObject("Scripting.Dictionary")
    Set sevName = CreateObject("Scripting.Dictionary")
    Set other = CreateObject("Scripting.Dictionary")
    Set otherDates = CreateObject("Scripting.Dictionary")

    For i = 1 To sevDatas.Count
        ReadSeven sevDatas(i), closeDate, sevAmt, sevQty, sevAdj, sevCnt, sevName, other, otherDates
    Next i

    If sevAmt.Count = 0 Then
        msg = ""
        For Each k In otherDates.Keys
            msg = msg & "  " & DateText(CLng(k))
        Next k
        MsgBox "세븐일레븐 파일에 " & DateText(closeDate) & " 자료가 없습니다." & vbLf & vbLf & _
               "판매박사 날짜 : " & DateText(closeDate) & vbLf & _
               "세븐 파일 날짜 :" & msg & vbLf & vbLf & _
               "같은 날짜의 세븐일레븐 파일을 넣어 주세요." & vbLf & _
               "([넣는곳]에 이전 날짜 파일이 남아 있다면 지워 주세요)", vbExclamation, TITLE
        Exit Sub
    End If

    ' ---- 비교 ----
    Set allKeys = CreateObject("Scripting.Dictionary")
    For Each k In panAmt.Keys
        allKeys(k) = 1
    Next k
    For Each k In sevAmt.Keys
        allKeys(k) = 1
    Next k

    Dim out() As Variant, hasP As Boolean, hasS As Boolean, sevZero As Boolean
    Dim p As Double, s As Double, rank As Long, status As String, note As String
    Dim nOk As Long, nChk As Long, nZero As Long, sumP As Double, sumS As Double, parts() As String

    n = allKeys.Count
    ReDim out(1 To n, 1 To 12)
    i = 0
    For Each k In allKeys.Keys
        i = i + 1
        parts = Split(CStr(k), "|")
        code = parts(0): kind = parts(1)
        hasP = panAmt.Exists(k)
        hasS = sevAmt.Exists(k)
        p = 0: s = 0
        If hasP Then p = Round(panAmt(k), 0)
        If hasS Then s = Round(sevAmt(k), 0)
        sumP = sumP + p: sumS = sumS + s
        sevZero = False
        If hasS Then sevZero = (s = 0 And sevQty(k) = 0)

        note = ""
        If hasP And hasS And Not sevZero And p = s Then
            status = "일치": rank = 9
        ElseIf hasP And hasS And Not sevZero Then
            status = "금액 다름": rank = 1
        ElseIf hasP Then
            status = "세븐에 없음": rank = 2
        ElseIf sevZero Then
            status = "확인 불필요(0원)": rank = 8
        Else
            status = "판매박사에 없음": rank = 3
            note = AddNote(note, "판매박사 다른 날짜 전표 / 조회 조건 확인")
        End If

        If hasS Then
            If sevAdj(k) > 0 Then note = AddNote(note, "점주가 " & ShortDate(sevAdj(k)) & "에 수정함")
            If sevCnt(k) > 1 Then note = AddNote(note, "세븐에 " & sevCnt(k) & "번 나눠 입력됨")
        End If
        If rank = 1 Or rank = 2 Then
            If other.Exists(code & "|" & kind & "|" & CStr(p)) Then
                note = AddNote(note, "세븐 " & other(code & "|" & kind & "|" & CStr(p)) & _
                                     "에 같은 금액 있음 → 입고일자 오입력 의심")
            End If
        End If

        If rank = 9 Then
            nOk = nOk + 1
        ElseIf rank <= 3 Then
            nChk = nChk + 1
        ElseIf rank = 8 Then
            nZero = nZero + 1
        End If

        out(i, 1) = status
        out(i, 2) = code
        If panName.Exists(code) Then out(i, 3) = panName(code) Else out(i, 3) = sevName(code)
        out(i, 4) = kind
        If hasP Then out(i, 5) = p
        If hasS Then out(i, 6) = s
        out(i, 7) = s - p
        If hasS Then out(i, 8) = sevQty(k)
        If hasS Then
            If sevAdj(k) > 0 Then out(i, 9) = CDate(sevAdj(k))
        End If
        out(i, 10) = note
        out(i, 11) = ""
        out(i, 12) = rank
    Next k

    ' ---- 결과 파일 만들기 ----
    Dim dayFolder As String, outPath As String, w As Workbook
    dayFolder = doneRoot & "\" & Format(CDate(closeDate), "yyyy-mm-dd")
    outPath = dayFolder & "\일정산결과_" & Format(CDate(closeDate), "yyyy-mm-dd") & ".xlsx"

    For Each w In Workbooks
        If LCase(w.FullName) = LCase(outPath) Then
            MsgBox "같은 날짜 결과 파일이 열려 있습니다." & vbLf & "그 파일을 닫고 다시 눌러 주세요.", vbExclamation, TITLE
            Exit Sub
        End If
    Next w
    If fso.FileExists(outPath) Then
        If MsgBox(DateText(closeDate) & " 결과 파일이 이미 있습니다." & vbLf & vbLf & _
                  "새로 만들까요? (기존 파일에 적은 확인메모는 지워집니다)", _
                  vbYesNo + vbQuestion, TITLE) <> vbYes Then Exit Sub
    End If

    Application.ScreenUpdating = False
    Application.DisplayAlerts = False
    Application.StatusBar = "일정산: 결과를 만드는 중..."

    Dim rb As Workbook, ws As Worksheet
    Set rb = Workbooks.Add(xlWBATWorksheet)
    Set ws = rb.Worksheets(1)
    ws.Name = "결과"
    WriteResultSheet ws, out, n, closeDate, nOk, nChk, nZero, sumP, sumS

    WriteRawSheet rb, "판매박사_원본", panData
    For i = 1 To sevDatas.Count
        If i = 1 Then
            WriteRawSheet rb, "세븐_원본", sevDatas(i)
        Else
            WriteRawSheet rb, "세븐_원본" & i, sevDatas(i)
        End If
    Next i
    ws.Activate
    ws.Range("A1").Select

    If Not fso.FolderExists(dayFolder) Then fso.CreateFolder dayFolder
    rb.SaveAs Filename:=outPath, FileFormat:=51

    RestoreApp

    msg = DateText(closeDate) & " 일정산이 끝났습니다." & vbLf & vbLf & _
          "전체 " & n & "건 중  일치 " & nOk & "건,  확인 필요 " & nChk & "건" & vbLf & vbLf & _
          "빨간 줄을 확인하고 [확인메모] 칸에 원인을 적은 뒤" & vbLf & _
          "저장(Ctrl+S) 해 주세요." & vbLf & vbLf & _
          "결과 파일 위치 : 완료\" & Format(CDate(closeDate), "yyyy-mm-dd") & vbLf & vbLf & _
          "※ [넣는곳]의 원본 파일은 그대로 남아 있습니다." & vbLf & _
          "   다음 일정산 전에 지우고 새 파일을 넣어 주세요."
    MsgBox msg, vbInformation, TITLE
End Sub

' ---------------------------------------------------------------------
'  세븐일레븐 파일 한 개 읽기
' ---------------------------------------------------------------------
Private Sub ReadSeven(d As Variant, ByVal closeDate As Long, sevAmt As Object, sevQty As Object, _
                      sevAdj As Object, sevCnt As Object, sevName As Object, _
                      other As Object, otherDates As Object)
    Dim cCode As Long, cName As Long, colDate As Long, cKind As Long, cQty As Long, cAdj As Long
    Dim amtCols(1 To 4) As Long, firstRow As Long, r As Long, j As Long
    Dim code As String, kind As String, kk As String, dk As Long, amt As Double, ak As Long
    Dim okey As String

    cCode = FindCol(d, 1, "점포코드")
    cName = FindCol(d, 1, "점포명")
    colDate = FindCol(d, 1, "입고일자")
    cKind = FindCol(d, 1, "매입구분")
    cQty = FindCol(d, 1, "수량")
    cAdj = FindCol(d, 1, "조정일자")
    If colDate = 0 Or cCode = 0 Or cKind = 0 Then Exit Sub

    ' 금액 : 2행의 과세/부가세/면세/영세 합계 (없으면 1행 입고원가)
    amtCols(1) = FindCol(d, 2, "과세")
    amtCols(2) = FindCol(d, 2, "부가세")
    amtCols(3) = FindCol(d, 2, "면세")
    amtCols(4) = FindCol(d, 2, "영세")
    If amtCols(1) + amtCols(2) + amtCols(3) + amtCols(4) > 0 Then
        firstRow = 3
    Else
        amtCols(1) = FindCol(d, 1, "입고원가")
        firstRow = 2
    End If

    For r = firstRow To UBound(d, 1)
        code = CodeKey(CellStr(d(r, cCode)))
        dk = DateKey(d(r, colDate))
        If code <> "" And code <> "합계" And dk > 0 Then
            kind = KindOf(d(r, cKind))
            amt = 0
            For j = 1 To 4
                If amtCols(j) > 0 Then amt = amt + Num(d(r, amtCols(j)))
            Next j
            kk = code & "|" & kind
            If dk = closeDate Then
                sevAmt(kk) = sevAmt(kk) + amt
                If cQty > 0 Then sevQty(kk) = sevQty(kk) + Num(d(r, cQty)) Else sevQty(kk) = sevQty(kk) + 0
                sevCnt(kk) = sevCnt(kk) + 1
                If cAdj > 0 Then
                    ak = DateKey(d(r, cAdj))
                    If ak > sevAdj(kk) Then sevAdj(kk) = ak
                Else
                    sevAdj(kk) = sevAdj(kk) + 0
                End If
                If Not sevName.Exists(code) And cName > 0 Then sevName(code) = Trim(CellStr(d(r, cName)))
            Else
                otherDates(dk) = 1
                If amt <> 0 Then
                    okey = kk & "|" & CStr(Round(amt, 0))
                    If other.Exists(okey) Then
                        If InStr(other(okey), ShortDate(dk)) = 0 Then other(okey) = other(okey) & ", " & ShortDate(dk)
                    Else
                        other(okey) = ShortDate(dk)
                    End If
                End If
            End If
        End If
    Next r
End Sub

' ---------------------------------------------------------------------
'  결과 시트 꾸미기
' ---------------------------------------------------------------------
Private Sub WriteResultSheet(ws As Worksheet, out() As Variant, ByVal n As Long, ByVal closeDate As Long, _
                             ByVal nOk As Long, ByVal nChk As Long, ByVal nZero As Long, _
                             ByVal sumP As Double, ByVal sumS As Double)
    Const HR As Long = 6
    Dim heads As Variant, r As Long, lastR As Long, rk As Long

    ws.Range("A1").Value = "일정산 결과   " & DateText(closeDate)
    ws.Range("A1").Font.Size = 16
    ws.Range("A1").Font.Bold = True

    ' ---- 요약 표 (3~4행) ----
    ws.Range("A3:G3").Value = Array("전체", "일치", "확인 필요", "확인 불필요" & vbLf & "(0원)", _
                                    "판매박사 합계", "세븐 합계", "차이" & vbLf & "(세븐-판매박사)")
    ws.Range("A4:G4").Value = Array(n, nOk, nChk, nZero, sumP, sumS, sumS - sumP)
    With ws.Range("A3:G3")
        .Font.Bold = True
        .Font.Color = RGB(255, 255, 255)
        .Interior.Color = RGB(68, 84, 106)
        .HorizontalAlignment = xlCenter
        .VerticalAlignment = xlCenter
        .WrapText = True
    End With
    ws.Rows(3).RowHeight = 32
    With ws.Range("A4:G4")
        .Font.Bold = True
        .Font.Size = 13
        .HorizontalAlignment = xlCenter
        .VerticalAlignment = xlCenter
        .NumberFormat = "#,##0;[Red]-#,##0"
        .Interior.Color = RGB(242, 242, 242)
    End With
    ws.Rows(4).RowHeight = 26
    ws.Range("B4").Interior.Color = RGB(226, 239, 218)
    ws.Range("B4").Font.Color = RGB(0, 128, 0)
    If nChk > 0 Then
        ws.Range("C4").Interior.Color = RGB(255, 226, 226)
        ws.Range("C4").Font.Color = RGB(192, 0, 0)
    End If
    ws.Range("D4").Font.Color = RGB(128, 128, 128)
    If Round(sumS - sumP, 0) <> 0 Then
        ws.Range("G4").Interior.Color = RGB(255, 226, 226)
    Else
        ws.Range("G4").Interior.Color = RGB(226, 239, 218)
        ws.Range("G4").Font.Color = RGB(0, 128, 0)
    End If
    With ws.Range("A3:G4").Borders
        .LineStyle = xlContinuous
        .Color = RGB(200, 200, 200)
    End With

    heads = Array("상태", "점포코드", "점포명", "구분", "판매박사 금액", "세븐 금액", "차액(세븐-판매박사)", _
                  "세븐 수량", "세븐 조정일자", "참고", "확인메모 (원인/조치)", "순위")
    ws.Range(ws.Cells(HR, 1), ws.Cells(HR, 12)).Value = heads
    ws.Cells(HR + 1, 1).Resize(n, 12).Value = out
    lastR = HR + n

    ws.Range(ws.Cells(HR + 1, 1), ws.Cells(lastR, 12)).Sort _
        Key1:=ws.Cells(HR + 1, 12), Order1:=xlAscending, _
        Key2:=ws.Cells(HR + 1, 3), Order2:=xlAscending, Header:=xlNo

    For r = HR + 1 To lastR
        rk = ws.Cells(r, 12).Value
        With ws.Range(ws.Cells(r, 1), ws.Cells(r, 11))
            If rk <= 3 Then
                .Interior.Color = RGB(255, 226, 226)
                ws.Cells(r, 1).Font.Bold = True
                ws.Cells(r, 1).Font.Color = RGB(192, 0, 0)
                ws.Cells(r, 11).Interior.Color = RGB(255, 248, 204)
            ElseIf rk = 8 Then
                .Font.Color = RGB(150, 150, 150)
            Else
                .Font.Color = RGB(110, 110, 110)
            End If
        End With
    Next r
    ws.Columns(12).ClearContents

    With ws.Range(ws.Cells(HR, 1), ws.Cells(HR, 11))
        .Font.Bold = True
        .Font.Color = RGB(255, 255, 255)
        .Interior.Color = RGB(68, 84, 106)
        .HorizontalAlignment = xlCenter
        .WrapText = True
    End With
    ws.Rows(HR).RowHeight = 30
    With ws.Range(ws.Cells(HR, 1), ws.Cells(lastR, 11)).Borders
        .LineStyle = xlContinuous
        .Color = RGB(200, 200, 200)
    End With

    ws.Range(ws.Cells(HR + 1, 5), ws.Cells(lastR, 7)).NumberFormat = "#,##0;[Red]-#,##0"
    ws.Range(ws.Cells(HR + 1, 8), ws.Cells(lastR, 8)).NumberFormat = "#,##0"
    ws.Range(ws.Cells(HR + 1, 9), ws.Cells(lastR, 9)).NumberFormat = "yyyy-mm-dd"
    ws.Range(ws.Cells(HR + 1, 2), ws.Cells(lastR, 2)).HorizontalAlignment = xlCenter
    ws.Range(ws.Cells(HR + 1, 4), ws.Cells(lastR, 4)).HorizontalAlignment = xlCenter
    ws.Range(ws.Cells(HR + 1, 9), ws.Cells(lastR, 9)).HorizontalAlignment = xlCenter

    ws.Columns(1).ColumnWidth = 16
    ws.Columns(2).ColumnWidth = 9
    ws.Columns(3).ColumnWidth = 22
    ws.Columns(4).ColumnWidth = 11
    ws.Columns(5).ColumnWidth = 14
    ws.Columns(6).ColumnWidth = 14
    ws.Columns(7).ColumnWidth = 16
    ws.Columns(8).ColumnWidth = 9
    ws.Columns(9).ColumnWidth = 12
    ws.Columns(10).ColumnWidth = 44
    ws.Columns(11).ColumnWidth = 36
    ws.Range(ws.Cells(HR + 1, 10), ws.Cells(lastR, 11)).WrapText = True

    ws.Range(ws.Cells(HR, 1), ws.Cells(lastR, 11)).AutoFilter
    ws.Activate
    ActiveWindow.FreezePanes = False
    ws.Cells(HR + 1, 1).Select
    ActiveWindow.FreezePanes = True
    ActiveWindow.DisplayGridlines = False
End Sub

Private Sub WriteRawSheet(rb As Workbook, ByVal nm As String, d As Variant)
    Dim ws As Worksheet
    Set ws = rb.Worksheets.Add(After:=rb.Worksheets(rb.Worksheets.Count))
    ws.Name = nm
    ws.Range("A1").Resize(UBound(d, 1), UBound(d, 2)).Value = d
    ws.Rows(1).Font.Bold = True
    ws.Columns.AutoFit
End Sub

' ---------------------------------------------------------------------
'  도우미 함수
' ---------------------------------------------------------------------
Private Function PrepareFolders(basePath As String, inbox As String, doneRoot As String) As Boolean
    basePath = ThisWorkbook.Path
    If basePath = "" Then
        MsgBox "이 파일을 먼저 내 컴퓨터 폴더에 저장한 뒤 다시 눌러 주세요.", vbExclamation, TITLE
        Exit Function
    End If
    If LCase(Left(basePath, 4)) = "http" Then
        MsgBox "이 파일이 OneDrive(인터넷) 위치에서 열려 있습니다." & vbLf & _
               "바탕화면 같은 내 컴퓨터 폴더에 복사해서 열어 주세요.", vbExclamation, TITLE
        Exit Function
    End If
    inbox = basePath & "\" & INBOX_NAME
    doneRoot = basePath & "\" & DONE_NAME
    If Not fso.FolderExists(inbox) Then fso.CreateFolder inbox
    If Not fso.FolderExists(doneRoot) Then fso.CreateFolder doneRoot
    PrepareFolders = True
End Function

Private Sub OpenFolder(ByVal p As String)
    On Error Resume Next
    ThisWorkbook.FollowHyperlink Address:=p, NewWindow:=True
End Sub

Private Sub RestoreApp()
    Application.ScreenUpdating = True
    Application.DisplayAlerts = True
    Application.StatusBar = False
End Sub

Private Function IsExcelFile(ByVal nm As String) As Boolean
    Dim ext As String
    If Left(nm, 2) = "~$" Then Exit Function
    ext = LCase(fso.GetExtensionName(nm))
    IsExcelFile = (ext = "xlsx" Or ext = "xls" Or ext = "xlsm")
End Function

Private Function ReadSheet(ByVal path As String) As Variant
    Dim wb As Workbook, ws As Worksheet, lastR As Long, lastC As Long
    Set wb = Workbooks.Open(Filename:=path, UpdateLinks:=0, ReadOnly:=True, AddToMru:=False)
    Set ws = wb.Worksheets(1)
    With ws.UsedRange
        lastR = .Row + .Rows.Count - 1
        lastC = .Column + .Columns.Count - 1
    End With
    If lastR < 2 Then lastR = 2
    If lastC < 2 Then lastC = 2
    ReadSheet = ws.Range(ws.Cells(1, 1), ws.Cells(lastR, lastC)).Value
    wb.Close SaveChanges:=False
End Function

Private Function DetectKind(d As Variant) As String
    If FindCol(d, 1, "상호명/고객") > 0 And FindCol(d, 1, "거래금액") > 0 Then
        DetectKind = "PAN"
    ElseIf FindCol(d, 1, "점포코드") > 0 And FindCol(d, 1, "매입구분") > 0 Then
        DetectKind = "SEV"
    End If
End Function

Private Function IncludeVendor(d As Variant, ByVal r As Long, ByVal cVendor As Long) As Boolean
    Dim v As String
    IncludeVendor = True
    If cVendor = 0 Then Exit Function
    v = CellStr(d(r, cVendor))
    If v <> "" And InStr(v, "세븐") = 0 Then IncludeVendor = False
End Function

Private Function CellStr(ByVal v As Variant) As String
    If IsError(v) Then Exit Function
    If IsNull(v) Then Exit Function
    CellStr = CStr(v)
End Function

Private Function Norm(ByVal v As Variant) As String
    Dim s As String
    s = CellStr(v)
    s = Replace(s, " ", "")
    s = Replace(s, ChrW(160), "")
    s = Replace(s, vbLf, "")
    s = Replace(s, vbCr, "")
    Norm = s
End Function

Private Function FindCol(d As Variant, ByVal r As Long, ByVal label As String) As Long
    Dim c As Long
    If r > UBound(d, 1) Then Exit Function
    For c = 1 To UBound(d, 2)
        If Norm(d(r, c)) = label Then
            FindCol = c
            Exit Function
        End If
    Next c
End Function

' "계산시장점 18335" → code=18335, nm=계산시장점
Private Sub SplitStore(ByVal full As String, code As String, nm As String)
    Dim s As String, p As Long, tail As String
    s = Trim(full)
    p = InStrRev(s, " ")
    If p > 0 Then
        tail = Mid(s, p + 1)
        If IsNumeric(tail) Then
            code = CodeKey(tail)
            nm = Trim(Left(s, p - 1))
            Exit Sub
        End If
    End If
    code = "코드없음:" & s
    nm = s
End Sub

Private Function CodeKey(ByVal s As String) As String
    s = Trim(s)
    Do While Len(s) > 1 And Left(s, 1) = "0"
        s = Mid(s, 2)
    Loop
    CodeKey = s
End Function

Private Function KindOf(ByVal v As Variant) As String
    Dim s As String
    s = Norm(v)
    If InStr(s, "반품") > 0 Then
        KindOf = "반품"
    ElseIf InStr(s, "입고") > 0 Then
        KindOf = "입고"
    Else
        KindOf = s
    End If
End Function

Private Function Num(ByVal v As Variant) As Double
    If IsError(v) Then Exit Function
    If IsNumeric(v) Then Num = CDbl(v)
End Function

Private Function DateKey(ByVal v As Variant) As Long
    Dim s As String
    If IsError(v) Or IsEmpty(v) Then Exit Function
    If VarType(v) = vbDate Then
        DateKey = CLng(Int(v))
        Exit Function
    End If
    If VarType(v) = vbString Then
        s = Trim(v)
        s = Replace(Replace(s, ".", "-"), "/", "-")
        If Len(s) >= 10 And Mid(s, 5, 1) = "-" And Mid(s, 8, 1) = "-" Then
            If IsNumeric(Left(s, 4)) And IsNumeric(Mid(s, 6, 2)) And IsNumeric(Mid(s, 9, 2)) Then
                DateKey = CLng(DateSerial(CInt(Left(s, 4)), CInt(Mid(s, 6, 2)), CInt(Mid(s, 9, 2))))
            End If
            Exit Function
        End If
        If Len(s) = 8 And IsNumeric(s) Then
            DateKey = CLng(DateSerial(CInt(Left(s, 4)), CInt(Mid(s, 5, 2)), CInt(Mid(s, 7, 2))))
            Exit Function
        End If
        If IsDate(s) Then DateKey = CLng(Int(CDate(s)))
        Exit Function
    End If
    If IsNumeric(v) Then
        If v > 30000 And v < 80000 Then DateKey = CLng(Int(v))
    End If
End Function

Private Function DateText(ByVal dk As Long) As String
    DateText = Format(CDate(dk), "yyyy-mm-dd") & " (" & WeekdayName(Weekday(CDate(dk)), True) & ")"
End Function

Private Function ShortDate(ByVal dk As Long) As String
    ShortDate = Month(CDate(dk)) & "/" & Day(CDate(dk))
End Function

Private Function AddNote(ByVal cur As String, ByVal add As String) As String
    If cur = "" Then AddNote = add Else AddNote = cur & " / " & add
End Function
