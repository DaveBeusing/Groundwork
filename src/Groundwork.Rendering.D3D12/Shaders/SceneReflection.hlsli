// Reflections from the image on screen. SceneReflection and SceneReflectionImage are the CPU references and explain the steps.
static const int MirrorLevels = 7;
static const int MirrorSteps = 256;
static const float MirrorThickness = 0.3;
static const float MirrorThicknessPerMeter = 0.02;
static const float MirrorEdge = 0.06;
static const float MirrorNudge = 1.0 / 64;
static const float MirrorFadeStart = 0.03;
static const float MirrorFadeEnd = 0.06;
// The sky, for a ray without an end. Infinity would leave no number for the fog.
static const float MirrorFar = 1e9;

struct MirrorView
{
    // Edge of the image at a view depth of one.
    float2 Edge;
    float DepthOffset;
    float DepthScale;
    float Near;
    int2 Size;
};

// In pixels from the upper left corner. A weight of zero leaves the computed sky.
struct MirrorHit
{
    float2 Place;
    float Weight;
    float ViewDepth;
};

float MirrorInverse(MirrorView view, float depth)
{
    return depth < 1 ? (view.DepthScale - depth) / view.DepthOffset : 0;
}

float3 MirrorRay(MirrorView view, float2 pixel)
{
    return float3((2 * pixel / view.Size - 1) * float2(1, -1) * view.Edge, 1);
}

float2 MirrorPixel(MirrorView view, float3 position)
{
    return (position.xy / (position.z * view.Edge) * float2(1, -1) + 1) * 0.5 * view.Size;
}

// Origin and directions in the axes of the camera. The first level is the depth of the scene itself.
MirrorHit TraceMirror(MirrorView view, Texture2D<float> first, Texture2D<float> pyramid, float2 start, float3 origin, float3 direction, float3 up)
{
    MirrorHit hit = (MirrorHit)0;
    if (!(dot(direction, up) > 0))
        return hit;
    // The ray ends where it leaves the image above or below, or reaches the near plane.
    float3 room = float3(view.Edge.y * origin.z - origin.y, view.Edge.y * origin.z + origin.y, origin.z - view.Near);
    float3 rate = float3(view.Edge.y * direction.z - direction.y, view.Edge.y * direction.z + direction.y, direction.z);
    float reach = MirrorFar;
    if (rate.x < 0) reach = min(reach, room.x / -rate.x);
    if (rate.y < 0) reach = min(reach, room.y / -rate.y);
    if (rate.z < 0) reach = min(reach, room.z / -rate.z);
    bool endless = reach == MirrorFar;
    float3 end = endless ? direction : origin + reach * direction;
    // Over the image, 1 / view depth is linear.
    float inverse = 1 / origin.z;
    float inverseStep = (endless ? 0 : 1 / end.z) - inverse;
    float2 last = MirrorPixel(view, end);
    float2 path = last - start;
    if (!(max(abs(path.x), abs(path.y)) > 1))
        return hit;
    float2 ahead = MirrorNudge * sign(path);
    // An axis without any way is never left.
    float2 inversePath = float2(path.x == 0 ? 0 : 1 / path.x, path.y == 0 ? 0 : 1 / path.y);
    int2 side = int2(path.x > 0 ? 1 : 0, path.y > 0 ? 1 : 0);
    float2 still = float2(path.x == 0 ? MirrorFar : 0, path.y == 0 ? MirrorFar : 0);

    int level = 0, steps = 0;
    float2 ends = (float2(int2(floor(start + ahead)) + side) - start) * inversePath + still;
    float at = min(ends.x, ends.y);
    bool inFront = true;
    float2 behind = 0;
    float behindDepth = 0;
    [loop]
    for (; steps < MirrorSteps && at < 1; steps++)
    {
        float2 place = start + at * path + ahead;
        int2 cell = int2(floor(place));
        if (cell.y < 0 || cell.y >= view.Size.y)
            break;
        // Beside the image the scene goes on like its last column.
        int2 pixel = int2(clamp(cell.x, 0, view.Size.x - 1), cell.y);
        ends = (float2(((cell >> level) + side) << level) - start) * inversePath + still;
        float next = min(min(ends.x, ends.y), 1);
        float depth;
        [branch]
        if (level == 0)
            depth = first.Load(int3(pixel, 0));
        else
            depth = pyramid.Load(int3(pixel >> level, level - 1));
        float nearest = MirrorInverse(view, depth);
        float enters = inverse + at * inverseStep, leaves = inverse + next * inverseStep;
        if (nearest == 0 || min(enters, leaves) > nearest)
        {
            // Everything in this cell lies behind the ray.
            inFront = true;
            at = next;
            level = min(level + 1, MirrorLevels - 1);
            continue;
        }
        if (level > 0)
        {
            level--;
            continue;
        }
        float surface = 1 / nearest;
        [branch]
        if (inFront && 1 / max(enters, leaves) <= surface + MirrorThickness + MirrorThicknessPerMeter * surface)
        {
            float meets = clamp((nearest - inverse) / inverseStep, at, next);
            // The reflecting surface lies below its own ray.
            float3 middle = MirrorRay(view, pixel + 0.5) * surface;
            float3 ray = MirrorRay(view, start + meets * path) / (inverse + meets * inverseStep);
            if (dot(middle - origin, up) > dot(ray - origin, up) / 2)
            {
                hit.Place = clamp(start + meets * path, pixel + MirrorNudge, pixel + 1 - MirrorNudge);
                hit.ViewDepth = surface;
                break;
            }
        }
        else
        {
            // The ray is behind something. It may come out again on the other side.
            if (inFront && leaves <= nearest)
            {
                behind = pixel + 0.5;
                behindDepth = surface;
            }
            inFront = leaves > nearest;
        }
        at = next;
    }
    if (hit.ViewDepth == 0)
    {
        // A ray that gives up is close to an edge. The thing at this edge is the best that is known.
        if (steps == MirrorSteps && inFront)
        {
            inFront = false;
            behind = start + at * path;
            behindDepth = 1 / (inverse + at * inverseStep);
        }
        if (inFront && !endless)
            return hit;
        // Blurred, the sky beside a mountain shows a part of it.
        hit.Place = inFront ? float2(clamp(last.x, 0.5, view.Size.x - 0.5), last.y) : behind;
        hit.ViewDepth = inFront ? MirrorFar : behindDepth;
    }
    float share = hit.Place.y / view.Size.y;
    hit.Weight = smoothstep(0, MirrorEdge, min(share, 1 - share));
    return hit;
}

// Color at the end of a ray, multiplied with the share of the scene there, and blurred by waves that are too small to see.
float4 ReadMirror(MirrorView view, Texture2D<float4> color, SamplerState filter, MirrorHit hit, float3 origin, float3 up, float facing, float variance)
{
    float3 way = MirrorRay(view, hit.Place) - origin / hit.ViewDepth;
    float pixels = view.Size.y / (2 * view.Edge.y);
    // At a low angle the blur is much higher than wide.
    float high = sqrt(2 * variance) * length(way) * pixels;
    float level = clamp(log2(max(max(2 * high * facing, 0.83 * high), 1)) - 1, 0, MirrorLevels - 2);
    float2 upward = float2(up.x, -up.y);
    upward /= max(length(upward), 0.0001);
    // Below the foot of the thing lies water again.
    float foot = -dot(way, up) * pixels;
    // Both textures reach over the edge of the image to a whole number of cells of the last level.
    float2 scale = 1.0 / (((view.Size + 63) >> 6) << 6);
    static const float places[4] = { -1.15, -0.32, 0.32, 1.15 };
    float4 sum = 0;
    [unroll]
    for (int index = 0; index < 4; index++)
        sum += color.SampleLevel(filter, (hit.Place + upward * max(places[index] * high, foot)) * scale, level);
    return sum * (hit.Weight / 4);
}
