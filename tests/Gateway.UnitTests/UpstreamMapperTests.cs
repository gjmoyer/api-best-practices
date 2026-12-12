using System.Text.Json;

using Gateway.Core.Models;
using Gateway.Core.Upstream;

namespace Gateway.UnitTests;

[TestClass]
public sealed class UpstreamMapperTests
{
    [TestMethod]
    public void MapSummary_HandlesEpochAndSlashDates_AndFlattensNestedExposures()
    {
        var record = CreateRecord(
            recordId: "A-100001",
            firstName: "Avery",
            middleName: "R.",
            lastName: "Castillo",
            dateOfBirth: JsonSerializer.SerializeToElement(315532800),
            exposures:
            [
                new UpstreamExposure
                {
                    TypeCode = 1,
                    Location = "Camp Victory",
                    StartDate = JsonSerializer.SerializeToElement(1042588800),
                    EndDate = JsonSerializer.SerializeToElement("11/20/2007"),
                    ConfidenceCode = 1
                },
                new UpstreamExposure
                {
                    TypeCode = 3,
                    Location = "Oak Ridge",
                    StartDate = JsonSerializer.SerializeToElement("01/15/2003"),
                    EndDate = JsonSerializer.SerializeToElement(1195516800),
                    ConfidenceCode = 2
                }
            ]);

        var summary = UpstreamMapper.MapSummary(record, "PER-000001");
        var exposures = UpstreamMapper.MapExposures(record);

        Assert.AreEqual("PER-000001", summary.PersonId);
        Assert.AreEqual("Avery R. Castillo", summary.FullName);
        Assert.AreEqual(new DateOnly(1980, 1, 1), summary.DateOfBirth);
        Assert.AreEqual(2, summary.ExposureCount);
        Assert.AreEqual(new DateOnly(2007, 11, 20), summary.LastExposureDate);
        Assert.AreEqual(2, exposures.Count);
        Assert.AreEqual(ExposureType.BurnPit, exposures[0].Type);
        Assert.AreEqual(Confidence.Confirmed, exposures[0].Confidence);
        Assert.AreEqual(new DateOnly(2003, 1, 15), exposures[1].StartDate);
        Assert.AreEqual(new DateOnly(2007, 11, 20), exposures[1].EndDate);
    }

    [TestMethod]
    public void MapSummary_WithNoExposures_ReturnsNullLastExposure()
    {
        var record = CreateRecord(
            dateOfBirth: JsonSerializer.SerializeToElement("01/01/1980"),
            exposures: []);

        var summary = UpstreamMapper.MapSummary(record, "PER-000002");

        Assert.AreEqual(0, summary.ExposureCount);
        Assert.IsNull(summary.LastExposureDate);
    }

    [TestMethod]
    public void MapExposures_UnknownTypeCode_ThrowsContractException()
    {
        var record = CreateRecord(
            dateOfBirth: JsonSerializer.SerializeToElement("01/01/1980"),
            exposures:
            [
                new UpstreamExposure
                {
                    TypeCode = 99,
                    Location = "Unknown",
                    StartDate = JsonSerializer.SerializeToElement("01/01/2000"),
                    EndDate = JsonSerializer.SerializeToElement("01/02/2000"),
                    ConfidenceCode = 1
                }
            ]);

        var exception = Assert.ThrowsExactly<UpstreamContractException>(
            () => UpstreamMapper.MapExposures(record));

        StringAssert.Contains(exception.Message, "unknown exposure type code 99");
    }

    [TestMethod]
    public void MapSummary_UnknownRecordStatus_ThrowsContractException()
    {
        var record = CreateRecord(recordStatus: 99);

        var exception = Assert.ThrowsExactly<UpstreamContractException>(
            () => UpstreamMapper.MapSummary(record, "PER-000001"));

        StringAssert.Contains(exception.Message, "unknown record status code 99");
    }

    [TestMethod]
    public void MapExposures_EndBeforeStart_ThrowsContractException()
    {
        var record = CreateRecord(
            dateOfBirth: JsonSerializer.SerializeToElement("01/01/1980"),
            exposures:
            [
                new UpstreamExposure
                {
                    TypeCode = 2,
                    Location = "Da Nang",
                    StartDate = JsonSerializer.SerializeToElement("02/02/2000"),
                    EndDate = JsonSerializer.SerializeToElement("01/01/2000"),
                    ConfidenceCode = 1
                }
            ]);

        Assert.ThrowsExactly<UpstreamContractException>(() => UpstreamMapper.MapExposures(record));
    }

    [TestMethod]
    public void UpstreamDate_UnsupportedFormat_ThrowsContractException()
    {
        Assert.ThrowsExactly<UpstreamContractException>(
            () => UpstreamDate.Parse(JsonSerializer.SerializeToElement("2000-13-40"), "dateOfBirth"));
    }

    [TestMethod]
    public void UpstreamDate_OutOfRangeEpoch_ThrowsContractException()
    {
        Assert.ThrowsExactly<UpstreamContractException>(
            () => UpstreamDate.Parse(JsonSerializer.SerializeToElement(253402300800L), "dateOfBirth"));
        Assert.ThrowsExactly<UpstreamContractException>(
            () => UpstreamDate.Parse(JsonSerializer.SerializeToElement(-62135596801L), "dateOfBirth"));
        Assert.ThrowsExactly<UpstreamContractException>(
            () => UpstreamDate.Parse(JsonSerializer.SerializeToElement(long.MaxValue), "dateOfBirth"));
    }

    [TestMethod]
    public void UpstreamDate_IsoDate_IsAccepted()
    {
        var parsed = UpstreamDate.Parse(JsonSerializer.SerializeToElement("2001-02-03"), "dateOfBirth");
        Assert.AreEqual(new DateOnly(2001, 2, 3), parsed);
    }

    private static UpstreamRecord CreateRecord(
        string recordId = "A-100001",
        string firstName = "Avery",
        string? middleName = null,
        string lastName = "Castillo",
        JsonElement dateOfBirth = default,
        IReadOnlyList<UpstreamExposure>? exposures = null,
        int recordStatus = 1)
    {
        return new UpstreamRecord
        {
            RecordId = recordId,
            FirstName = firstName,
            MiddleName = middleName,
            LastName = lastName,
            RecordStatus = recordStatus,
            DateOfBirth = dateOfBirth.ValueKind == JsonValueKind.Undefined
                ? JsonSerializer.SerializeToElement("01/01/1980")
                : dateOfBirth,
            ServicePeriods =
            [
                new UpstreamServicePeriod
                {
                    StartDate = JsonSerializer.SerializeToElement("01/01/2000"),
                    EndDate = JsonSerializer.SerializeToElement("01/01/2010"),
                    Exposures = exposures?.ToList() ?? []
                }
            ]
        };
    }
}