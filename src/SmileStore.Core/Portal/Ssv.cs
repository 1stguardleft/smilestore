using System.Text;

namespace SmileStore.Core.Portal;

// 넥사크로 SSV(PlatformSsv) 형식 인코더/디코더 (analysis.txt 4.7, 참고 코드 document/파트너포탈/API/SevenApiReference/Ssv.cs)
//
// 레코드 구분자 RS = 0x1E, 필드 구분자 US = 0x1F, NULL 값 = 0x03
//
//   SSV:utf-8 RS
//   변수명=값 RS ...                 (응답은 "ErrorCode:int=0"처럼 타입이 붙어 옴)
//   Dataset:이름 RS
//   _RowType_ US 컬럼명:타입(크기) US ... RS
//   N US 값 US 값 ... RS            ← 행. RowType: N=보통, U=수정, I=추가, D=삭제, O=수정 전 원본
//   RS                              ← 빈 레코드로 Dataset 끝

/// <summary>SSV 데이터셋 하나(컬럼 정의 + 행).</summary>
public sealed class SsvDataset
{
    public string Name { get; }
    /// <summary>컬럼 정의 원문. 예 : "itemCd:string(32)"</summary>
    public List<string> ColumnDefs { get; } = new();
    /// <summary>컬럼 이름. 예 : "itemCd"</summary>
    public List<string> Columns { get; } = new();
    /// <summary>행 타입과 값(NULL은 null).</summary>
    public List<SsvRow> Rows { get; } = new();

    public SsvDataset(string name) => Name = name;

    public void AddColumn(string name, string type)
    {
        Columns.Add(name);
        ColumnDefs.Add($"{name}:{type}");
    }

    public int IndexOf(string column) => Columns.IndexOf(column);

    public int Col(string column)
    {
        int i = Columns.IndexOf(column);
        if (i < 0) throw new KeyNotFoundException($"{Name}에 '{column}' 컬럼이 없습니다");
        return i;
    }
}

/// <summary>SSV 행 하나. Values 길이 = 컬럼 수.</summary>
public sealed record SsvRow(string RowType, string?[] Values);

/// <summary>SSV 메시지(변수 + 데이터셋).</summary>
public sealed class SsvMessage
{
    public const char RS = '\u001e', US = '\u001f', NUL = '\u0003';

    // 변수는 보낸 순서를 지키기 위해 목록으로 둔다(화면이 보내는 순서 그대로).
    private readonly List<KeyValuePair<string, string>> _variables = new();

    public IReadOnlyList<KeyValuePair<string, string>> Variables => _variables;
    public List<SsvDataset> Datasets { get; } = new();

    public void SetVariable(string name, string value)
    {
        int i = _variables.FindIndex(v => v.Key == name);
        if (i >= 0) _variables[i] = new(name, value);
        else _variables.Add(new(name, value));
    }

    public string? GetVariable(string name)
    {
        foreach (var v in _variables) if (v.Key == name) return v.Value;
        return null;
    }

    public SsvDataset? FindDataset(string name) => Datasets.FirstOrDefault(d => d.Name == name);

    /// <summary>SSV 문자열을 읽는다. "SSV:"로 시작하지 않으면 FormatException.</summary>
    public static SsvMessage Parse(string text)
    {
        if (text is null || !text.StartsWith("SSV:", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("SSV 형식이 아닙니다.");

        var msg = new SsvMessage();
        var recs = text.Split(RS);
        SsvDataset? cur = null;
        bool expectHeader = false;

        for (int i = 1; i < recs.Length; i++) // recs[0] = "SSV:UTF-8"
        {
            var r = recs[i];
            if (r.StartsWith("Dataset:", StringComparison.Ordinal))
            {
                cur = new SsvDataset(r["Dataset:".Length..]);
                msg.Datasets.Add(cur);
                expectHeader = true;
                continue;
            }
            if (cur is null)
            {
                if (r.Length == 0) continue;
                int eq = r.IndexOf('=');
                if (eq > 0)
                {
                    var key = r[..eq];
                    int colon = key.IndexOf(':');           // "ErrorCode:int"
                    if (colon > 0) key = key[..colon];
                    var value = r[(eq + 1)..];
                    msg.SetVariable(key, value == NUL.ToString() ? "" : value);
                }
                continue;
            }
            if (expectHeader)
            {
                foreach (var d in r.Split(US).Skip(1))      // 첫 칸은 "_RowType_"
                {
                    cur.ColumnDefs.Add(d);
                    cur.Columns.Add(d.Split(':')[0]);
                }
                expectHeader = false;
                continue;
            }
            if (r.Length == 0) { cur = null; continue; }   // Dataset 끝

            var f = r.Split(US);
            var vals = new string?[cur.Columns.Count];
            for (int c = 0; c < vals.Length; c++)
            {
                var v = c + 1 < f.Length ? f[c + 1] : "";
                vals[c] = v == NUL.ToString() ? null : v;
            }
            cur.Rows.Add(new SsvRow(f[0], vals));
        }
        return msg;
    }

    /// <summary>요청 본문으로 만든다. 컬럼 타입은 화면이 보내는 그대로 대문자(STRING(32))로 바꾼다.</summary>
    public string Serialize()
    {
        var sb = new StringBuilder("SSV:utf-8").Append(RS);
        foreach (var (k, v) in _variables)
        {
            CheckValue(v);
            sb.Append(k).Append('=').Append(v).Append(RS);
        }
        foreach (var ds in Datasets)
        {
            sb.Append("Dataset:").Append(ds.Name).Append(RS);
            sb.Append("_RowType_");
            foreach (var d in ds.ColumnDefs) sb.Append(US).Append(UpperType(d));
            sb.Append(RS);
            foreach (var row in ds.Rows)
            {
                if (row.Values.Length != ds.Columns.Count)
                    throw new InvalidOperationException($"{ds.Name} 행의 값 수({row.Values.Length})가 컬럼 수({ds.Columns.Count})와 다릅니다.");
                sb.Append(row.RowType);
                foreach (var v in row.Values)
                {
                    if (v is null) { sb.Append(US).Append(NUL); continue; }
                    CheckValue(v);
                    sb.Append(US).Append(v);
                }
                sb.Append(RS);
            }
            sb.Append(RS);
        }
        return sb.ToString();
    }

    // 값에 구분 문자가 들어가면 본문이 깨지므로 보내지 않는다.
    private static void CheckValue(string v)
    {
        if (v.IndexOfAny([RS, US, NUL]) >= 0)
            throw new InvalidOperationException("SSV 값에 구분 문자(0x1E/0x1F/0x03)가 들어 있습니다.");
    }

    // 응답은 "string(32)", 요청은 "STRING(32)"으로 보냄 (화면이 보내는 그대로)
    private static string UpperType(string def)
    {
        int i = def.IndexOf(':');
        return i < 0 ? def : def[..(i + 1)] + def[(i + 1)..].ToUpperInvariant();
    }
}
