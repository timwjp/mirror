using UnityEngine;

public class CameraBackground : MonoBehaviour
{
    public int deviceIndex = 0;
    public bool mirrorX = true;

    private WebCamTexture webCamTexture;
    private Renderer quadRenderer;

    void Start()
    {
        quadRenderer = GetComponent<Renderer>();

        WebCamDevice[] devices = WebCamTexture.devices;

        if (devices.Length == 0)
        {
            Debug.LogError("No webcam device found.");
            return;
        }

        Debug.Log("Available cameras:");
        for (int i = 0; i < devices.Length; i++)
        {
            Debug.Log(i + ": " + devices[i].name);
        }

        if (deviceIndex < 0 || deviceIndex >= devices.Length)
        {
            deviceIndex = 0;
        }

        webCamTexture = new WebCamTexture(devices[deviceIndex].name, 1280, 720, 30);
        webCamTexture.Play();

        quadRenderer.material = new Material(Shader.Find("Unlit/Texture"));
        quadRenderer.material.mainTexture = webCamTexture;

        if (mirrorX)
        {
            transform.localScale = new Vector3(
                -Mathf.Abs(transform.localScale.x),
                transform.localScale.y,
                transform.localScale.z
            );
        }
    }

    void OnDestroy()
    {
        StopCamera();
    }

    void OnDisable()
    {
        StopCamera();
    }

    private void StopCamera()
    {
        if (webCamTexture != null && webCamTexture.isPlaying)
        {
            webCamTexture.Stop();
        }
    }
}
