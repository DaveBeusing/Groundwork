#ifndef GROUNDWORK_PRECISE_PROP_POSITION
#define GROUNDWORK_PRECISE_PROP_POSITION
// The scalar operation graph is part of the compiled profile. Keep normalization,
// rotation, translation, offset and projection precise; do not use normalize/cross/mad.
precise float4 PropPositionQuaternion(int4 packed)
{
    precise float x = (float)packed.x, y = (float)packed.y;
    precise float z = (float)packed.z, w = (float)packed.w;
    precise float xx = x*x, yy = y*y, zz = z*z, ww = w*w;
    precise float xy = xx+yy, zw = zz+ww;
    precise float norm = xy+zw;
    precise float inverse = rsqrt(norm);
    precise float4 q = float4(x*inverse, y*inverse, z*inverse, w*inverse);
    return q;
}
precise float3 PropPositionCross(float3 a, float3 b)
{
    precise float p0 = a.y*b.z, p1 = a.z*b.y;
    precise float p2 = a.z*b.x, p3 = a.x*b.z;
    precise float p4 = a.x*b.y, p5 = a.y*b.x;
    precise float3 result = float3(p0-p1, p2-p3, p4-p5);
    return result;
}
precise float3 PropPositionLocal(float3 position, float scale, float4 q,
    float3 translation, float3 cellOffset)
{
    precise float3 v = float3(position.x*scale, position.y*scale, position.z*scale);
    precise float3 c = PropPositionCross(q.xyz, v);
    precise float3 t = float3(2*c.x, 2*c.y, 2*c.z);
    precise float3 wt = float3(q.w*t.x, q.w*t.y, q.w*t.z);
    precise float3 c2 = PropPositionCross(q.xyz, t);
    precise float3 first = v+wt;
    precise float3 rotated = first+c2;
    precise float3 translated = rotated+translation;
    precise float3 result = translated+cellOffset;
    return result;
}
precise float4 PropPositionClip(float3 position, row_major float4x4 matrix)
{
    precise float4 x = position.x * matrix[0];
    precise float4 y = position.y * matrix[1];
    precise float4 z = position.z * matrix[2];
    precise float4 xy = x + y;
    precise float4 xyz = xy + z;
    precise float4 result = xyz + matrix[3];
    return result;
}
#endif
