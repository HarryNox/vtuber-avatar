Shader "Hidden/VTuber/PreviewChecker"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "black" {}
        _CheckerSize ("Checker Size", Float) = 16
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
            float4 _MainTex_TexelSize;
            float _CheckerSize;

            float4 frag(v2f_img i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                float2 cell = floor(i.uv * _MainTex_TexelSize.zw / _CheckerSize);
                float checker = fmod(cell.x + cell.y, 2) < 1 ? 0.32 : 0.24;
                float3 bg = GammaToLinearSpace(checker.xxx);
                return float4(lerp(bg, c.rgb, c.a), 1);
            }
            ENDCG
        }
    }
}
