Shader "Yui/Background/Lattice"
{
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            float4 _Eye; // xyz in avatar heights relative to floor, w = response
            float3 _RayX, _RayY, _RayZ;
            struct v2f { float4 pos:SV_POSITION; float4 screen:TEXCOORD0; };
            v2f vert(float4 vertex:POSITION)
            {
                v2f o; o.pos=UnityObjectToClipPos(vertex); o.screen=ComputeScreenPos(o.pos); return o;
            }
            float hash(float2 p)
            {
                float3 q=frac(p.xyx*float3(.1031,.1030,.0973));
                q+=dot(q,q.yzx+33.33);
                return frac((q.x+q.y)*q.z);
            }
            float stroke(float d, float width)
            {
                return 1.-smoothstep(0.,width,abs(d));
            }
            float pulse(float d, float width)
            {
                return exp2(-abs(d)*width);
            }
            // Different depths of rising light paths with a moving tracer.
            float rails(float2 p, float count, float t, float px)
            {
                float x=p.x*count, id=floor(x);
                float2 s=float2(id,count);
                float a=hash(s), b=hash(s+8.);
                float y=p.y-.19;
                float d=abs(frac(x)-.1-.8*b)/count;
                float mask=smoothstep(.08,.6,a)*smoothstep(-.02,.06,y)*(1.-smoothstep(.09,.81,y+(1.-a)*.35));
                float trail=frac(y*.65-t*(.017+.044*b)+hash(s+5.));
                float k=stroke(d,px*(1.+a));
                return mask*(.095*k+.083*pulse(d,count*2.)+
                       (pow(trail,20.)*(1.-smoothstep(.991,1.,trail)))*(.7*k+.37*pulse(d,240.)));
            }
            float particles(float2 p,float cells,float t,float px)
            {
                float2 g=p*cells, id=floor(g);
                float h=hash(id);
                float2 d=abs(frac(g)-.18-.64*float2(hash(id+2.),hash(id+5.)))/cells;
                float l=length(d);
                float intensity=smoothstep(.69,1.,h)*(.63+.37*sin(t*(.54+h)+h*120.));
                float r=.033/cells+px*.45;
                float glint=stroke(min(d.x,d.y),px)*stroke(l,5.*r)*step(.94,h);
                return intensity*(stroke(max(d.x,d.y),r)+glint+.49*pulse(l,1./r));
            }
            float ticks(float angle, float count, float w)
            {
                return stroke(frac(angle*count+.5)-.5,w);
            }
            // Thin segmented orbital tracks. Keep a quiet area around the face.
            float orbit(float2 p, float t, float px)
            {
                float a=atan2(p.y,p.x+.00001)*.15915494;
                float r=length(p);
                float phase=frac(a-t*.008);
                float u=frac(phase*5.);
                float f=smoothstep(.07,.08,u)*(1.-smoothstep(.974,1.,u));
                float s=stroke(r-.352,px)*(.27+.41*pow(u,4.))*f;
                s+=stroke(r-.358,.002)*ticks(phase,120.,.09)*.5*f;
                s+=stroke(r-.366,px)*.22;
                s+=stroke(r-.345,.0018)*step(.83,frac(3.*(a+t*.012)))*.53;
                s+=.47*pulse(r-.352,145.)*pow(u,9.)*(1.-smoothstep(.943,1.,u));
                return s;
            }
            float3 pad(float2 uv,float3 color,float t,float3 tint)
            {
                float3 ray=_RayZ+_RayX*(uv.x*2.-1.)+_RayY*(uv.y*2.-1.);
                float2 hit=_Eye.xz-ray.xz*(_Eye.y/min(-.0001,ray.y));
                float r=length(hit);
                float aa=clamp(fwidth(r),.001,.025);
                if (ray.y>=-.001 || _Eye.y<=0. || r>.72) return color;
                float k=saturate(_Eye.w);
                float a=atan2(hit.x+.0001,hit.y)*.15915494;
                float sw=frac(4.*(a+t*.018));
                float gate=smoothstep(.06,.07,sw)*(1.-smoothstep(.92,.94,sw));
                float outer=.241+.006*sin(1.4*t)+k*.035;
                float core=.56*stroke(r-.183,aa+.002)+.4*stroke(r-.198,aa);
                core+=.8*stroke(r-outer,aa+.003)*gate+.6*stroke(r-outer-.026,aa)*ticks(a-t*.01,48.,.2);
                float light=.56*pulse(r-.183,46.)+.49*pulse(r-outer,95.)*gate+.25*pulse(r-.2,12.);
                float wave=frac(t*.32);
                light+=.48*sin(wave*3.14159)*pulse(r-.22-.25*wave,76.);
                color=lerp(color,float3(.029,.069,.158),.83*(1.-smoothstep(.18,.254,r)));
                color+=tint*(light*(.77+.63*k)+core*.8)+float3(.64,.83,1.)*core*.44;
                return color*(1.-.66*exp(-r*r*99.));
            }
            fixed4 frag(v2f i):SV_Target
            {
                float2 uv=i.screen.xy/i.screen.w;
                float aspect=_ScreenParams.x/_ScreenParams.y, px=1./_ScreenParams.y;
                float2 p=float2((uv.x-.5)*aspect,uv.y);
                float t=_Time.y;
                float y=p.y-.216;
                float edge=smoothstep(.04,.43,abs(p.x));
                float k=saturate(_Eye.w);
                float3 cyan=float3(.12,.81,1.);
                float3 violet=float3(.63,.37,1.);
                float3 tint=lerp(cyan,violet,smoothstep(-.32,.32,p.x+.034*sin(.51*t)));
                float3 c=float3(.022,.045,.111)+float3(.024,.045,.096)*pulse(y-.21,3.);
                c+=float3(.049,.087,.16)*exp(-4.*dot(p-float2(0,.65),p-float2(0,.65)));
                c+=tint*(.22+.2*edge)*pulse(y,5.2);
                float band=rails(p+float2(.21,0),17.,t,px)+rails(p,49.,t,px)*.61;
                c+=tint*(.26+.74*edge)*band;
                c+=tint*orbit(p-float2(0,.63),t,px)*(.8+.4*k);
                float depth=max(.005,-y);
                float2 grid=float2(p.x,.29)*.96/depth;
                float2 gridAA=max(fwidth(grid),.001);
                float2 g=1.-smoothstep(0.,gridAA*.94,abs(frac(grid+.5)-.5));
                g*=1.-smoothstep(.14,.57,gridAA);
                float f=smoothstep(.016,.136,-y);
                c+=tint*(max(g.x,g.y)*.18+g.x*g.y*.39)*f;
                c+=tint*(.22*pulse(y,57.)+.44*pulse(y,420.))*(.26+.74*edge);
                c+=float3(.58,.91,1.)*(particles(p-float2(0,.019*t),13.,t,px)
                    +.51*particles(p-float2(.3,.009*t),27.,t,px))*(.53+.47*edge);
                c=pad(uv,c,t,lerp(tint,cyan,.16+.46*k));
                c*=1.-.39*dot(uv-.5,uv-.5);
                c+=(hash(floor(i.pos.xy))-.5)*.008;
                #ifndef UNITY_COLORSPACE_GAMMA
                    c=GammaToLinearSpace(c);
                #endif
                return fixed4(c,1);
            }
            ENDCG
        }
    }
    Fallback Off
}
