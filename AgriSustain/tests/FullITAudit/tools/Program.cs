using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

var root=Path.GetFullPath(args[0]);
var output=args[1];
var methods=new List<object>();
foreach(var file in Directory.EnumerateFiles(Path.Combine(root,"tests"),"*.cs",SearchOption.AllDirectories)
    .Where(p=>!p.Contains(Path.DirectorySeparatorChar+"obj"+Path.DirectorySeparatorChar)
        && !p.Contains(Path.DirectorySeparatorChar+"bin"+Path.DirectorySeparatorChar)
        && !p.Contains(Path.DirectorySeparatorChar+"TestResults"+Path.DirectorySeparatorChar)))
{
    var tree=CSharpSyntaxTree.ParseText(File.ReadAllText(file));
    foreach(var m in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
    {
        var ns=string.Join(".",m.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n=>n.Name.ToString()));
        var types=string.Join(".",m.Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(t=>t.Identifier.Text));
        var attrs=m.AttributeLists.SelectMany(a=>a.Attributes).Select(a=>a.ToString()).ToArray();
        var classAttrs=m.Ancestors().OfType<TypeDeclarationSyntax>().SelectMany(t=>t.AttributeLists)
            .SelectMany(a=>a.Attributes).Select(a=>a.ToString()).ToArray();
        methods.Add(new {name=m.Identifier.Text,fqn=ns+"."+types+"."+m.Identifier.Text,
            file=Path.GetRelativePath(root,file).Replace('\\','/'),line=tree.GetLineSpan(m.Span).StartLinePosition.Line+1,
            endLine=tree.GetLineSpan(m.Span).EndLinePosition.Line+1,
            attributes=attrs,classAttributes=classAttrs,
            isTest=attrs.Any(a=>a.Contains("Fact")||a.Contains("Theory")),
            calls=m.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(i=>i.Expression.ToString()).ToArray(),
            code=m.ToFullString()});
    }
}
File.WriteAllText(output,JsonSerializer.Serialize(methods,new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"Indexed {methods.Count} methods.");
