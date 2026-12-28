using System.IO;
using FileDock.Model3D.Geometry;

namespace FileDock.Model3D.Acis;

/// <summary>STEP に書くボディ 1 つ。Name は変換の結果の部品の名前になる（同じ名前で置き場所・色を引く）。</summary>
/// <param name="FaceColor">面の記録の番号 → 色（面ごとに色を変えてあるときだけ）。</param>
internal sealed record AcisStepBody(AcisFile File, int Body, string Name, Func<int, ModelColor?>? FaceColor = null);

/// <summary>書いた結果。</summary>
internal readonly record struct AcisStepResult(int Bodies, int Faces, int SkippedFaces);

/// <summary>ボディの並びを、ボディごとに 1 つの製品（PRODUCT）にした STEP に書く。置き場所は書かない（呼び出し側が三角形にした後で当てる）。</summary>
internal static class AcisStepDocument
{
    public static AcisStepResult Write(Stream stream, IReadOnlyList<AcisStepBody> bodies, CancellationToken ct = default)
    {
        using var step = new StepText(stream);
        var app = step.Add("APPLICATION_CONTEXT('automotive design')");
        step.Add($"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,#{app})");
        var productContext = step.Add($"PRODUCT_CONTEXT('',#{app},'mechanical')");
        var definitionContext = step.Add($"PRODUCT_DEFINITION_CONTEXT('part definition',#{app},'design')");
        var length = step.Add("(LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.))");
        var angle = step.Add("(NAMED_UNIT(*) PLANE_ANGLE_UNIT() SI_UNIT($,.RADIAN.))");
        var solid = step.Add("(NAMED_UNIT(*) SI_UNIT($,.STERADIAN.) SOLID_ANGLE_UNIT())");
        var tolerance = step.Add($"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE(1.E-05),#{length},'distance_accuracy_value','')");
        var context = step.Add("(GEOMETRIC_REPRESENTATION_CONTEXT(3) "
            + $"GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT((#{tolerance})) GLOBAL_UNIT_ASSIGNED_CONTEXT((#{length},#{angle},#{solid})) REPRESENTATION_CONTEXT('',''))");
        var origin = step.Axis(Vec3.Zero, new Vec3(0, 0, 1), new Vec3(1, 0, 0));

        var writers = new Dictionary<AcisFile, AcisStepWriter>(ReferenceEqualityComparer.Instance);
        var styled = new List<(int Item, ModelColor Color)>();
        var count = 0;
        foreach (var body in bodies)
        {
            ct.ThrowIfCancellationRequested();
            if (!writers.TryGetValue(body.File, out var writer)) writers[body.File] = writer = new AcisStepWriter(body.File, step, ct);
            var items = writer.WriteBody(body.Body, body.FaceColor, styled);
            if (items.Count == 0) continue;
            count++;
            var name = StepText.Text(body.Name);
            var product = step.Add($"PRODUCT({name},{name},'',(#{productContext}))");
            step.Add($"PRODUCT_RELATED_PRODUCT_CATEGORY('part',$,(#{product}))");
            var formation = step.Add($"PRODUCT_DEFINITION_FORMATION('','',#{product})");
            var definition = step.Add($"PRODUCT_DEFINITION('design','',#{formation},#{definitionContext})");
            var shape = step.Add($"PRODUCT_DEFINITION_SHAPE('','',#{definition})");
            // 立体と面の集まりが混ざることもあるので、どちらも入れられる種類にする
            var representation = step.Add($"SHAPE_REPRESENTATION('',{StepText.List([origin, .. items])},#{context})");
            step.Add($"SHAPE_DEFINITION_REPRESENTATION(#{shape},#{representation})");
        }
        WriteColors(step, styled, context);
        return new AcisStepResult(count, writers.Values.Sum(w => w.WrittenFaces), writers.Values.Sum(w => w.SkippedFaces));
    }

    private static void WriteColors(StepText step, List<(int Item, ModelColor Color)> styled, int context)
    {
        if (styled.Count == 0) return;
        var styles = new Dictionary<ModelColor, int>();
        var items = new List<int>(styled.Count);
        foreach (var (item, color) in styled)
        {
            if (!styles.TryGetValue(color, out var style))
            {
                var rgb = step.Add($"COLOUR_RGB('',{StepText.Number(color.R)},{StepText.Number(color.G)},{StepText.Number(color.B)})");
                var fill = step.Add($"FILL_AREA_STYLE('',(#{step.Add($"FILL_AREA_STYLE_COLOUR('',#{rgb})")}))");
                var side = step.Add($"SURFACE_SIDE_STYLE('',(#{step.Add($"SURFACE_STYLE_FILL_AREA(#{fill})")}))");
                styles[color] = style = step.Add($"PRESENTATION_STYLE_ASSIGNMENT((#{step.Add($"SURFACE_STYLE_USAGE(.BOTH.,#{side})")}))");
            }
            items.Add(step.Add($"STYLED_ITEM('color',(#{style}),#{item})"));
        }
        step.Add($"MECHANICAL_DESIGN_GEOMETRIC_PRESENTATION_REPRESENTATION('',{StepText.List(items)},#{context})");
    }
}
