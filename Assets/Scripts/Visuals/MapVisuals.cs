using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Dresses the painted map at startup: sand on every painted cell, sandstone around it, and the
/// shadows the walls cast. Visual only - the painted tilemap stays the source of truth for
/// WalkableMap, so repainting the map needs no other change.
/// </summary>
[RequireComponent(typeof(Tilemap))]
public class MapVisuals : MonoBehaviour
{
    [Header("First sprite is the common one")]
    [SerializeField] private Sprite[] floor;
    [SerializeField] private Sprite[] walls;

    [Header("Shadows on floor cells")]
    [SerializeField] private Sprite shadowNorth;
    [SerializeField] private Sprite shadowWest;
    [SerializeField] private Sprite shadowNorthWest;
    [SerializeField] private Sprite shadowCorner;

    [SerializeField, Min(1)] private int wallThickness = 2;

    private const int FloorOrder = -3;
    private const int ShadowOrder = -2;
    private const int WallOrder = -1;

    private void Start()
    {
        Tilemap map = GetComponent<Tilemap>();
        TilemapRenderer mapRenderer = GetComponent<TilemapRenderer>();
        mapRenderer.sortingOrder = FloorOrder;

        Tilemap wallMap = AddLayer("Walls", WallOrder, mapRenderer);
        Tilemap shadowMap = AddLayer("Shadows", ShadowOrder, mapRenderer);

        Tile[] floorTiles = MakeFlippedTiles(floor);
        Tile[] wallTiles = MakeTiles(walls);
        Tile north = MakeTile(shadowNorth), west = MakeTile(shadowWest);
        Tile northWest = MakeTile(shadowNorthWest), corner = MakeTile(shadowCorner);

        map.CompressBounds();
        BoundsInt bounds = map.cellBounds;

        for (int x = bounds.xMin - wallThickness; x < bounds.xMax + wallThickness; x++)
        {
            for (int y = bounds.yMin - wallThickness; y < bounds.yMax + wallThickness; y++)
            {
                Vector3Int cell = new Vector3Int(x, y, 0);

                if (!map.HasTile(cell))
                {
                    if (IsNearFloor(map, cell))
                        wallMap.SetTile(cell, wallTiles[Pick(x, y, 65, wallTiles.Length)]);
                    continue;
                }

                // Four flips per sprite, so the pattern does not visibly repeat.
                int variant = Pick(x, y, 80, floor.Length);
                map.SetTile(cell, floorTiles[variant * 4 + (int)(Hash(x, y, 1) % 4)]);

                bool wallNorth = !map.HasTile(cell + Vector3Int.up);
                bool wallWest = !map.HasTile(cell + Vector3Int.left);

                if (wallNorth && wallWest) shadowMap.SetTile(cell, northWest);
                else if (wallNorth) shadowMap.SetTile(cell, north);
                else if (wallWest) shadowMap.SetTile(cell, west);
                else if (!map.HasTile(cell + new Vector3Int(-1, 1, 0))) shadowMap.SetTile(cell, corner);
            }
        }
    }

    private bool IsNearFloor(Tilemap map, Vector3Int cell)
    {
        for (int dx = -wallThickness; dx <= wallThickness; dx++)
            for (int dy = -wallThickness; dy <= wallThickness; dy++)
                if (map.HasTile(cell + new Vector3Int(dx, dy, 0)))
                    return true;
        return false;
    }

    private Tilemap AddLayer(string layerName, int order, TilemapRenderer like)
    {
        GameObject layer = new GameObject(layerName);
        layer.transform.SetParent(transform.parent, false);
        layer.transform.localPosition = transform.localPosition;

        Tilemap tilemap = layer.AddComponent<Tilemap>();
        TilemapRenderer tilemapRenderer = layer.AddComponent<TilemapRenderer>();
        tilemapRenderer.sharedMaterial = like.sharedMaterial;
        tilemapRenderer.sortingLayerID = like.sortingLayerID;
        tilemapRenderer.sortingOrder = order;
        return tilemap;
    }

    // Same cell, same look on every machine and every run.
    private static uint Hash(int x, int y, int salt)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + salt * 1274126177);
        h = (h ^ (h >> 13)) * 1274126177u;
        return h ^ (h >> 16);
    }

    // Index 0 for commonPercent of the cells, the others share the rest.
    private static int Pick(int x, int y, int commonPercent, int count)
    {
        if (count < 2 || Hash(x, y, 2) % 100 < commonPercent)
            return 0;
        return 1 + (int)(Hash(x, y, 3) % (uint)(count - 1));
    }

    private static Tile MakeTile(Sprite sprite)
    {
        Tile tile = ScriptableObject.CreateInstance<Tile>();
        tile.sprite = sprite;
        tile.colliderType = Tile.ColliderType.None;
        return tile;
    }

    private static Tile[] MakeTiles(Sprite[] sprites)
    {
        Tile[] tiles = new Tile[sprites.Length];
        for (int i = 0; i < sprites.Length; i++)
            tiles[i] = MakeTile(sprites[i]);
        return tiles;
    }

    private static Tile[] MakeFlippedTiles(Sprite[] sprites)
    {
        Tile[] tiles = new Tile[sprites.Length * 4];
        for (int i = 0; i < tiles.Length; i++)
        {
            tiles[i] = MakeTile(sprites[i / 4]);
            tiles[i].flags = TileFlags.LockAll; // without LockTransform the tilemap ignores the flip
            tiles[i].transform = Matrix4x4.Scale(new Vector3((i & 1) == 0 ? 1 : -1, (i & 2) == 0 ? 1 : -1, 1));
        }
        return tiles;
    }
}
