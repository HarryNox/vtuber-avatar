Shader "Hidden/VTuber/OutputComposite"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "black" {}
        _Background ("Background", Color) = (0, 0, 0, 0)
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _Background;

            float4 frag(v2f_img i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                float a = saturate(c.a);
                if (_Background.a > 0.5)
                    return float4(c.rgb + _Background.rgb * (1 - a), 1);
                float3 straight = a > 0.0001 ? c.rgb / a : 0;
                return float4(saturate(straight), a);
            }
            ENDCG
        }
    }
}
