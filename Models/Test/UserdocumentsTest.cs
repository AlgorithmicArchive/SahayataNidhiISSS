namespace SahayataNidhi.Models.Test;

/// <summary>Row of the sandbox table userdocuments_test (clone of userdocuments): test sanction letters.</summary>
public class UserdocumentsTest
{
    public int Fileid { get; set; }
    public string Filename { get; set; } = null!;
    public string Filetype { get; set; } = null!;
    public int Filesize { get; set; }
    public byte[] Filedata { get; set; } = null!;
    public string? Documenttype { get; set; }
    public DateTime Updatedat { get; set; }
}
