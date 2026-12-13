using San9.Content.Scenarios;

namespace San9.Application.Tests;

/// <summary>
/// Test helper for session-appended officer definitions. The fork's original helper is not
/// distributed with the patch layer; this reconstruction mirrors TraineeGeneration's definition
/// shape and the text keys the trainee identity tests assert.
/// </summary>
internal static class TraineeOfficerDefaults
{
    public static OfficerDefaults Person(int id, string surname = "赵", string given = "四",
        string? courtesy = "", int flagGlyph = 42, string? portrait = "portrait/786") =>
        OfficerDefaults.Create(id) with
        {
            NameKey = $"created.{id}.name",
            Surname = surname,
            Name = surname + given,
            CourtesyName = courtesy,
            CourtesyNameKey = courtesy is null ? null : $"created.{id}.courtesy",
            Biography = "由兵士拔擢。",
            BiographyKey = $"created.{id}.biography",
            PortraitKey = portrait,
            FlagGlyph = flagGlyph,
            BirthYear = 168,
            AppearanceYear = 186,
            War = 78,
            Intelligence = 71,
            Politics = 55,
            Leadership = 46,
            TacticProficiencies = [120, 0, 0, 0, 0, 0, 0, 0, 0],
            BloodlineId = null
        };
}
