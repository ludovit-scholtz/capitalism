using HotChocolate.Language;

namespace Api.Utilities;

/// <summary>
/// The fields an operation runs at its root, with inline fragments and fragment spreads expanded. Anything that decides by
/// field name has to use this: looking at the direct selections alone lets a fragment hide a field.
/// </summary>
public static class GraphQlRootFields
{
    public static List<FieldNode> Of(DocumentNode document, OperationDefinitionNode operation)
    {
        var fragments = document.Definitions.OfType<FragmentDefinitionNode>().ToLookup(fragment => fragment.Name.Value);
        var fields = new List<FieldNode>();
        var spread = new HashSet<string>(StringComparer.Ordinal);

        void Collect(SelectionSetNode selections)
        {
            foreach (var selection in selections.Selections)
            {
                switch (selection)
                {
                    case FieldNode field when field.Name.Value != "__typename":
                        fields.Add(field);
                        break;
                    case InlineFragmentNode inline:
                        Collect(inline.SelectionSet);
                        break;
                    case FragmentSpreadNode reference when spread.Add(reference.Name.Value):
                        foreach (var fragment in fragments[reference.Name.Value])
                        {
                            Collect(fragment.SelectionSet);
                        }

                        break;
                }
            }
        }

        Collect(operation.SelectionSet);
        return fields;
    }
}
