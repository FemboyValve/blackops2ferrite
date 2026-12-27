namespace T6.Game;
internal static class T6ActorClaimOracle
{
internal sealed record Case(string Name, byte Keep, byte Conditional, uint[] Origin, uint[] Offset, uint[] Node, uint[] Goal, uint Radius, uint Height, int Volume, bool Expected, byte After);
internal static readonly Case[] Cases = [
new("default_at_node",0,0,[0u,0u,0u],[0u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,true,0),
new("horizontal_equal15",0,0,[0u,0u,0u],[1097859072u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,true,0),
new("horizontal_above15",0,0,[0u,0u,0u],[1097859073u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,false,0),
new("vertical_equal80",0,0,[0u,0u,1117782016u],[0u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,true,0),
new("vertical_above80",0,0,[0u,0u,1117782017u],[0u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,false,0),
new("vertical_unordered",0,0,[0u,0u,2143289344u],[0u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,true,0),
new("horizontal_unordered",0,0,[0u,0u,0u],[2143289344u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,false,0),
new("keep_unconditional_overrides",1,0,[1148846080u,1148846080u,1148846080u],[0u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,true,0),
new("keep_conditional_goal",0,1,[1148846080u,1148846080u,1148846080u],[0u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,0,true,1),
new("conditional_height_rejected",0,1,[0u,0u,0u],[0u,0u],[0u,0u,0u],[0u,0u,1117913088u],1101004800u,1117782016u,0,true,0),
new("conditional_radius_rejected",0,1,[0u,0u,0u],[0u,0u],[0u,0u,0u],[1101529088u,0u,0u],1101004800u,1117782016u,0,true,0),
new("conditional_unordered_height",0,1,[1148846080u,1148846080u,1148846080u],[0u,0u],[0u,0u,0u],[0u,0u,2143289344u],1101004800u,1117782016u,0,true,1),
new("conditional_unordered_radius",0,1,[1148846080u,1148846080u,1148846080u],[0u,0u],[0u,0u,0u],[2143289344u,0u,0u],1101004800u,1117782016u,0,true,1),
new("conditional_volume_contact",0,1,[1148846080u,1148846080u,1148846080u],[0u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,1,true,1),
new("conditional_volume_miss",0,1,[1148846080u,1148846080u,1148846080u],[0u,0u],[0u,0u,0u],[0u,0u,0u],1101004800u,1117782016u,2,false,0),
];
}