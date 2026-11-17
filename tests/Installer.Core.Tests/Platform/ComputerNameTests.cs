using Installer.Core.Platform;

namespace Installer.Core.Tests.Platform;

public class ComputerNameTests
{
    [Theory]
    [InlineData("lâm thao", "LamThao")]
    [InlineData("  hòa  bình ", "HoaBinh")]
    [InlineData("phòng kế-toán 2", "PhongKeToan2")]
    [InlineData("đông anh", "DongAnh")]
    [InlineData("HoaBinh", "HoaBinh")]       // mixed case kept
    [InlineData("UBND", "UBND")]             // all-caps acronym kept
    [InlineData("BanQLDA", "BanQLDA")]       // two-capital name kept
    [InlineData("LAM THAO", "LAMTHAO")]      // typed all-caps stays all-caps
    public void Unit_keeps_typed_capitals_without_marks(string input, string expected) =>
        Assert.Equal(expected, ComputerName.NormalizeUnit(input));

    [Theory]
    [InlineData("pth-kt-qlvbdh01", "PTH-KT-QLVBDH01")]
    [InlineData("máy đơn vị 1", "MAY-DON-VI-1")]
    public void Computer_name_is_upper_case_without_marks(string input, string expected) =>
        Assert.Equal(expected, ComputerName.Normalize(input));

    [Theory]
    [InlineData("PTH-KT-QLVBDH01", true)]
    [InlineData("PTH-LAMTHAO-QLVBDH01", true)]   // > 15 chars: allowed, only warned about
    [InlineData("", false)]
    [InlineData("12345", false)]
    [InlineData("-PTH", false)]
    [InlineData("PTH_01", false)]
    [InlineData("PTH 01", false)]
    public void Validation(string name, bool ok) => Assert.Equal(ok, ComputerName.Validate(name) is null);
}
