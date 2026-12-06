using System;
using System.IO.Compression;
using System.Numerics;
using System.Threading;
using NUnit.Framework.Constraints;
using Unity.Collections;
using UnityEngine;
using UnityEngine.UI;
using System.Collections.Generic;

public class Lightning : MonoBehaviour
{
    public GameObject cellPrefab;

    public const int HEIGHT = 180;
    public const int WIDTH = 320;
    public const float CELL_SIZE = 50f;

    private float potentialScale = 100000000f;
    private float fieldScale = 100000f;
    private float chargeScale = 1.2e-9f;
    private float breakdownThreshold = 50000f;

    //the 3 main regions x value
    private float upperX;
    private float middleX;
    private float bottomX;

    private UnityEngine.Vector2Int leaderTip;

    public RawImage display;

    private Cell[,] cells;
    private Texture2D texture;
    private Color[] pixels;
    private bool[,] breakDownEligible;

    Color negative = new Color(0.1f, 0.3f, 1.0f); // Blue
    Color neutral  = new Color(0.05f, 0.05f, 0.08f); // Near black
    Color positive = new Color(1.0f, 0.15f, 0.1f); // Red
    Color borderColor = new Color(0.27f, 0.33f, 0.41f); // Slate Gray

    //fields having to do with lightning
    private float channelPotential;
    private float eta = 2f;
    private float propagationThreshold = 10000f;
    private bool lightningGrowing = false;

    public enum ViewMode
    {
        Potential,
        ElectricField,
        ChargeDensity
    }

    public ViewMode viewMode = ViewMode.Potential;

    private enum Material
    {
        air,
        water,
        wood,
        copper
    }
    
    struct Cell
    {
        public float charge;
        public float electricPotential;
        public float ionLevel;
        public float conductivity;
        public UnityEngine.Vector2 electricField;
        public bool isActive;
        public Material material;
        public bool fixedPotential;


        public Cell(float charge, float electricPotential, bool fixedPotential)
        {
            this.charge = charge;
            this.electricPotential = electricPotential;
            this.fixedPotential = fixedPotential;

            this.electricField = UnityEngine.Vector2.zero;
            this.ionLevel = 0f;
            this.conductivity = 0.2f;
            this.isActive = false;
            this.material = Material.air;
    
        }
    }
    
    struct GrowthCandidate
    {
        public int x;
        public int y;
        public float weight;
    }

    private readonly UnityEngine.Vector2Int[] directions =
    {
        new(0, 1),
        new(0, -1),
        new(1, 0),
        new(-1, 0)
    };

    //runs once at the start of the program
    void Start()
    {
        GenerateInitialConditions();

        SolvePotentialsAndCalculateElectricField(5000);

        UpdateIonization();

        InitLightning();

        Render();

        FindMaxElectricField();
    }
    
    //runs every frame
    void Update()
    {
        if (lightningGrowing)
        {
            GrowLightning();
        }

        Render();
    }

    //returns color based off potential
    Color GetPotentialColor(float potential)
    {
        float normalized = Mathf.Clamp(potential / potentialScale, -1f, 1f);



        if (normalized < 0f)
        {
            return Color.Lerp(neutral, negative, -normalized);
        }
        else
        {
            return Color.Lerp(neutral, positive, normalized);
        }
    }

    //gets the charge for a given cell, using the Gaussian distribution
    float GetCharge(int x, int y)
    {
        float noise = Mathf.PerlinNoise(x * 0.025f, y * 0.025f);
        float variation = Mathf.Lerp(0.8f, 1.3f, noise);

        float upperPositive = 0.8e-9f * 
            Gaussian(x, y, upperX, 150f, 45f, 12f); //experimental

        float middleNegative = -1.2e-9f * 
            Gaussian(x, y, middleX, 110f, 48f, 13f); //experimental

        float lowerPositive = 0.9e-9f * 
            Gaussian(x, y, bottomX, 70f, 28f, 9f); //experimental

        
        return (upperPositive + middleNegative + lowerPositive) * variation;
    }

    //creates the necessary items for the grid
    void InitializeGrid()
    {
        cells = new Cell[HEIGHT, WIDTH];
        breakDownEligible = new bool[HEIGHT, WIDTH];

        texture = new Texture2D(WIDTH, HEIGHT);
        pixels = new Color[WIDTH * HEIGHT];

        texture.filterMode = FilterMode.Point;
        texture.wrapMode = TextureWrapMode.Clamp;

        display.texture = texture;        
    }

    //instantiates each cell and gives it a potential
    void CreateCells()
    {
        for (int y = 0; y < HEIGHT; y++)
        {
            for (int x = 0; x < WIDTH; x++)
            {
                float groundNoise = Mathf.PerlinNoise(x * 0.08f, 0.0f);
                int groundTop = 10 + Mathf.RoundToInt(groundNoise * 12.0f);

                bool isGround = y <= groundTop;

                float charge = isGround ? 0.0f : GetCharge(x, y);
                float potential = 0.0f;

                cells[y,x] = new Cell(charge, potential, isGround);
            }
        }
    }

    //creates the cells and smooths their potentials
    void GenerateInitialConditions()
    {
        //get the random centers for the 3 main regions
        float centerX = WIDTH / 2;
        upperX = centerX + UnityEngine.Random.Range(-25f, 25f);
        middleX = centerX + UnityEngine.Random.Range(-25f, 25f);
        bottomX = centerX + UnityEngine.Random.Range(-25f, 25f);


        InitializeGrid();
        CreateCells();
    }

    //renders the new pixels and updates the texture
    void Render()
    {
        UpdatePixels();

        texture.SetPixels(pixels);
        texture.Apply();
    }

    //gets the potential for each cell and assigns it
    void UpdatePixels()
    {
        for (int y = 0; y < HEIGHT; y++)
        {
            for (int x = 0; x < WIDTH; x++)
            {
                int index = y * WIDTH + x;

                if (x < 2 || x > WIDTH - 3 || y < 2 || y > HEIGHT - 3) //border pixel
                {
                    pixels[index] = borderColor;
                    continue;
                }

                if (cells[y, x].isActive)
                {
                    pixels[index] = Color.white;
                    continue;
                }

                if (viewMode == ViewMode.Potential)
                {
                    pixels[index] = GetPotentialColor(cells[y, x].electricPotential);
                }
                else if (viewMode == ViewMode.ElectricField)
                {
                    float strength = cells[y, x].electricField.magnitude;
                    pixels[index] = GetElectricFieldColor(strength);
                }
                else if (viewMode == ViewMode.ChargeDensity)
                {
                    pixels[index] = GetChargeDensityColor(cells[y, x].charge);
                }
    
            }
        }
    }

    //create vector2 for each cell for electric field
    void CalculateElectricField()
    {
        for (int y = 1; y < HEIGHT - 1; y++)
        {
            for (int x = 1; x < WIDTH - 1; x++)
            {
                float left = cells[y, x - 1].electricPotential;
                float right = cells[y, x + 1].electricPotential;
                float top = cells[y + 1, x].electricPotential;
                float down = cells[y - 1, x].electricPotential;

                float fieldX = -(right - left) / (2f * CELL_SIZE);
                float fieldY = -(top - down) / (2f * CELL_SIZE);

                cells[y, x].electricField = new UnityEngine.Vector2(fieldX, fieldY);
            }
        }
    }

    //calculate air cells potentials
    void SolvePotentials(int maxIterations = 5000)
    {

        const float tolerance = 0.1f;
        for (int iteration = 0; iteration < maxIterations; iteration++)
        {
            float maxChange = 0f;
        
            for (int y = 1; y < HEIGHT - 1; y++)
            {

                for (int x = 1; x < WIDTH - 1; x++)
                {
                    if (cells[y, x].fixedPotential)
                    {
                        continue;
                    }

                    float oldPotential = cells[y, x].electricPotential;
                    const float epsilon = 8.85418782e-12f * 1.0006f;

                    float average = (
                        cells[y + 1, x].electricPotential +
                        cells[y - 1, x].electricPotential + 
                        cells[y, x + 1].electricPotential +
                        cells[y, x - 1].electricPotential +
                        cells[y, x].charge * CELL_SIZE * CELL_SIZE / epsilon
                    ) / 4f;

                    cells[y, x].electricPotential = average;

                    float change = Mathf.Abs(average - oldPotential);

                    maxChange = Mathf.Max(maxChange, change);
                }
            }

            ApplyBoundryConditions();

            if (maxChange < tolerance)
            {
                //Debug.Log($"Converged after {iteration + 1} iterations");
                break;
            }
        }
    }

    //solve potentials and calculate electric field
    void SolvePotentialsAndCalculateElectricField(int maxIterations = 5000)
    {
        SolvePotentials(maxIterations);
        CalculateElectricField();
    }

    //get the electric field color
    Color GetElectricFieldColor(float strength)
    {
        float normalized = Mathf.Clamp01(strength / fieldScale);

        return Color.Lerp(Color.black, Color.yellow, normalized);
    }

    //get charge density color
    Color GetChargeDensityColor(float charge)
    {
        float normalized = Mathf.Clamp(charge / chargeScale, -1f, 1f);

        if (normalized < 0.0f)
        {
            return Color.Lerp(neutral, negative, -normalized);
        }
        return Color.Lerp(neutral, positive, normalized);
    }

    //helper to get gaussian
    float Gaussian(float x, float y, float centerX, float centerY, float sigmaX, float sigmaY)
    {
        float dx = (x - centerX) / sigmaX;
        float dy = (y - centerY) / sigmaY;

        return Mathf.Exp(-0.5f * (dx * dx + dy * dy));
    }

    //makes boundry cells have the same conditions as the outline ones
    void ApplyBoundryConditions()
    {
        for (int y = 1; y < HEIGHT - 1; y++)
        {
            if (!cells[y, 0].fixedPotential)
            {
                cells[y, 0].electricPotential = cells[y, 1].electricPotential;
            }
            if (!cells[y, WIDTH - 1].fixedPotential)
            {
                cells[y, WIDTH - 1].electricPotential = cells[y, WIDTH - 2].electricPotential;
            }
        }

        for (int x = 0; x < WIDTH - 1; x++)
        {
            if (!cells[0, x].fixedPotential)
            {
                cells[0, x].electricPotential = cells[1, x].electricPotential;
            }
            if (!cells[HEIGHT - 1, x].fixedPotential)
            {
                cells[HEIGHT - 1, x].electricPotential = cells[HEIGHT - 2, x].electricPotential;
            }
        }
    }

    //finds the max electric field x and y
    void FindMaxElectricField()
    {
        float mx = 0f;
        int mx_x = 0;
        int mx_y = 0;

        for (int y = 0; y < HEIGHT; y++)
        {
            for (int x = 0; x < WIDTH; x++)
            {
                if (cells[y, x].electricField.magnitude > mx)
                {
                    mx = cells[y, x].electricField.magnitude;
                    mx_x = x;
                    mx_y = y;
                }
            }
        }

        //Debug.Log($"Maximum electric field: {mx:E2} V/m, x: {mx_x} y: {mx_y}");
    }

    //finds the cells that are breakdown eligible
    void UpdateIonization()
    {
        int count = 0;

        for (int x = 1; x < WIDTH - 1; x++)
        {
            for (int y = 1; y < HEIGHT - 1; y++)
            {
                float magnitude = cells[y, x].electricField.magnitude;

                breakDownEligible[y, x] = magnitude >= breakdownThreshold;

                if (breakDownEligible[y, x])
                {
                    count++;
                }
            }
        }

        Debug.Log($"Cells eligible to undergo dielectric breakdown: {count}");
    }

    //init lightning, finding the head of the branch
    void InitLightning()
    {
        float maxField = 0f;
        int bestX = -1;
        int bestY = -1;

        for (int y = 1; y < HEIGHT - 1; y++)
        {
            for (int x = 1; x < WIDTH - 1; x++)
            {
                if (!breakDownEligible[y, x])
                {
                    continue;
                }

                if (cells[y, x].charge >= 0f)
                {
                    continue;
                }
                
                if (cells[y, x].fixedPotential)
                {
                    continue;
                }

                if (Mathf.Abs(x - middleX) > 48f || Mathf.Abs(y - 110f) > 26f)
                {
                    continue;
                }

                float field = cells[y, x].electricField.magnitude;

                if (field > maxField)
                {
                    maxField = field;
                    bestX = x;
                    bestY = y;
                }
            }
        }
        if (bestX == -1 || bestY == -1)
        {
            Debug.LogWarning($"No valid lightning spots found");
            return;
        }

        channelPotential = cells[bestY, bestX].electricPotential;

        ActivateCell(bestX, bestY);

        leaderTip = new (bestX, bestY);

        lightningGrowing = true;

        //Debug.Log($"Lightning started at {bestX}, {bestY}, level: {maxField:E2}");

    }

    //activate a cell for lightning
    void ActivateCell(int x, int y)

    {
        cells[y, x].ionLevel = 1f;
        cells[y, x].isActive = true;
        cells[y, x].fixedPotential = true;
        cells[y, x].electricPotential = channelPotential;
    }

    //loops through all cells and examines the active cells neighbors
    List<GrowthCandidate> GetGrowthCandidates()
    {
        List<GrowthCandidate> candidates = new();

        for (int y = 1; y < HEIGHT; y++)
        {
            for (int x = 1; x < WIDTH; x++)
            {
                if (!cells[y, x].isActive) continue;

                foreach (var direction in directions)
                {
                    int nx = x + direction.x;
                    int ny = y + direction.y;

                    if (nx < 1 || nx >= WIDTH - 1 || ny < 1 || ny >= HEIGHT - 1) continue;

                    if (cells[ny, nx].isActive) continue;

                    float potentialDifference = Mathf.Abs(
                        cells[ny, nx].electricPotential - cells[y, x].electricPotential
                    );

                    float field = potentialDifference / CELL_SIZE;

                    if (field <= propagationThreshold) continue;

                    float weight = Mathf.Pow((field - propagationThreshold) / propagationThreshold, eta);

                    if (direction.y == -1)
                    {
                        weight *= 3f;
                    }
                    if (direction.y == 1)
                    {
                        weight *= 0.5f;
                    }


                    candidates.Add(new GrowthCandidate
                    {
                        x = nx,
                        y = ny,
                        weight = weight
                    });
                }
            }
        }

        return candidates;
    }

    GrowthCandidate SelectCandidate(List<GrowthCandidate> candidates)
    {
        float totalWeight = 0f;

        foreach (var candidate in candidates)
        {
            totalWeight += candidate.weight;
        }

        float random = UnityEngine.Random.Range(0f, totalWeight);

        foreach (var candidate in candidates)
        {
            random -= candidate.weight;

            if (random <= 0f) return candidate;
        }

        return candidates[candidates.Count - 1];
    }

    void GrowLightning()
    {
        List<GrowthCandidate> candidates = GetGrowthCandidates();

        if (candidates.Count == 0)
        {
            lightningGrowing = false;
            Debug.Log("NO LIGHTNING :(");
            return;
        }

        GrowthCandidate selected = SelectCandidate(candidates);

        if (cells[selected.y, selected.x].fixedPotential) //ground
        {
            cells[selected.y, selected.x].isActive = true;
            lightningGrowing = false;
            Debug.Log("YAY, WE HIT GROUND");
            return;
        }

        ActivateCell(selected.x, selected.y);

        SolvePotentialsAndCalculateElectricField(50);
    }
}
