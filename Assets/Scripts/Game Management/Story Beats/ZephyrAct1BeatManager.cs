using System.Collections;
using UnityEngine;
using PixelCrushers.DialogueSystem;
using Com.LuisPedroFonseca.ProCamera2D;

/// <summary>
/// Beat manager for Act1_Zephyr (the wreck): the Sentinel intro cutscene and the Owen storm rescue.
///
/// Replay rule: loadBeats() only RESTORES end-state. The one-shot cutscene lives in playSentinelIntro(),
/// guarded by the current beat.
/// </summary>
public class ZephyrAct1BeatManager : sceneBeatManager
{
    // ---- Beat lines ----
    // Beat line 0 - Sentinel intro cutscene
    //   0 => not played
    //   1 => played; the Sentinel is on patrol (committed + saved when the cutscene ends, so quitting
    //        mid-cutscene replays it from the start)
    private const int INTRO_LINE = 0;
    // Beat line 1 - Owen rescue (the storm + Owen runs in + hoverbike unlock)
    //   0 => not started
    //   1 => storm is on and Owen has been sent for (committed + saved at the start). Reloading from here
    //        restores a stable checkpoint: Owen waiting at owenMeetPoint, talk to him with Interact
    //   2 => Owen met the player: Owen's Farm is a travel destination and the hoverbike is usable
    private const int OWEN_LINE = 1;
    private const int BEAT_LINE_COUNT = 2;
    private const string OWENS_FARM_LOCATION = "OWEN'S FARM";

    [Header("Sentinel intro")]
    [ES3NonSerializable] public Enemy sentinel; // starts inactive; its pace route is where the intro run ends
    [ES3NonSerializable] public Transform sentinelSpawnPoint;
    [ES3NonSerializable] public ProCamera2DCinematics sentinelIntroCinematic;
    [Tooltip("Cinematic target index that reveals the Sentinel and starts its run (the spawn point target)")]
    public int revealTargetIndex = 0;
    [Tooltip("1 = the Sentinel's normal movement speed")]
    public float sentinelRunSpeedModifier = 1f;
    [Tooltip("If the Sentinel hasn't arrived this many seconds after the cinematic starts, force the cutscene to end")]
    public float introTimeout = 30f;

    [Header("Owen rescue")]
    [ES3NonSerializable] public NonCombatChar owen; // starts inactive; its own Interact conversation is the pickup conversation
    [ES3NonSerializable] public Transform owenSpawnPoint; // north of the player; Owen's run starts here
    [ES3NonSerializable] public Transform owenMeetPoint; // where Owen waits when the run is skipped or the save is reloaded
    [ES3NonSerializable] public GameObject owenWalkTrigger; // child of Owen: arrival circle that starts the pickup conversation
    [ES3NonSerializable] public GameObject owenDialogue; // child of Owen: DialogueSystemTrigger (OnEnable) started by the walk trigger
    [ES3NonSerializable] public ProCamera2DCinematics owenCinematic;
    [ES3NonSerializable] public Collider2D hoverbikeTrigger; // the hoverbike's isTrigger collider; disabled = not interactable
    [Tooltip("Seconds between the storm starting and Owen appearing")]
    [ES3NonSerializable] public float owenArrivalDelay = 6f;
    [ES3NonSerializable] public float owenRunSpeed = 12f;
    [Tooltip("If Owen hasn't reached the player this many real seconds after the run starts, he is parked at the meet point instead")]
    [ES3NonSerializable] public float owenRescueTimeout = 25f;

    private bool rescueRunning = false;
    private bool owenArrived = false;
    private bool rescuePlayerFrozen = false;
    private bool deathSubscribed = false;
    private Coroutine rescueRoutine;

    private bool introRunning = false;
    private bool sentinelArrived = false;
    private bool cinematicDone = false;
    private bool revealStarted = false;
    private bool playerFrozen = false;
    private bool subscribedToTitle = false;
    private Coroutine introRoutine;

    protected override void initializeData()
    {
        beatMatrix = new int[BEAT_LINE_COUNT];
    }

    protected override void Start()
    {
        base.Start();
        subscribeToTitle();
        subscribeToDeath();
    }

    private void OnEnable()
    {
        subscribeToTitle();
        subscribeToDeath();
    }

    private void OnDisable()
    {
        unsubscribeFromTitle();
        unsubscribeFromDeath();
    }

    private void subscribeToDeath()
    {
        if (deathSubscribed || GameEvents.current == null)
            return;

        GameEvents.current.onPlayerDeath += abortRescue;
        deathSubscribed = true;
    }

    private void unsubscribeFromDeath()
    {
        if (!deathSubscribed || GameEvents.current == null)
            return;

        GameEvents.current.onPlayerDeath -= abortRescue;
        deathSubscribed = false;
    }

    private void subscribeToTitle()
    {
        if (subscribedToTitle || GameEvents.current == null)
            return;

        GameEvents.current.onReturnToTitle += handleReturnToTitle;
        GameEvents.current.onSceneTransitionComplete += abortRescue; // a later scene loaded: never leave a freeze behind
        subscribedToTitle = true;
    }

    private void unsubscribeFromTitle()
    {
        if (!subscribedToTitle || GameEvents.current == null)
            return;

        GameEvents.current.onReturnToTitle -= handleReturnToTitle;
        GameEvents.current.onSceneTransitionComplete -= abortRescue;
        subscribedToTitle = false;
    }

    // sceneBeatManager is a DontDestroyOnLoad singleton that never tears itself down, so if this one
    // survived to the title screen it would destroy the next scene's beat manager. Remove it explicitly.
    private void handleReturnToTitle()
    {
        abortIntro();
        abortRescue();
        unsubscribeFromTitle();
        unsubscribeFromDeath();
        GameEvents.current.onPreviousSceneDataLoaded -= previousSceneDataLoaded;

        if (instance == this)
            instance = null;

        Destroy(gameObject);
    }

    private void OnDestroy()
    {
        abortIntro();
        abortRescue();
    }

    protected override void loadBeats()
    {
        if (beatMatrix.Length < BEAT_LINE_COUNT)
            System.Array.Resize(ref beatMatrix, BEAT_LINE_COUNT);

        // Skip-story dev override: treat the intro as already played.
        if (shouldSkipBeats())
            beatMatrix[INTRO_LINE] = 1;

        // This manager is DontDestroyOnLoad, so scene refs can be dead if we're loading another scene.
        if (beatMatrix[INTRO_LINE] >= 1 && sentinel != null && !sentinel.isDead) // a killed Sentinel stays dead
            sentinel.gameObject.SetActive(true); // paces from its own Start; no cinematic here

        if (shouldSkipBeats())
            beatMatrix[OWEN_LINE] = 2;

        restoreOwenRescue();
    }

    // End-state only: no cinematic, no dialogue launch, no storm start (the tempest flag replays the storm itself).
    private void restoreOwenRescue()
    {
        int line = beatMatrix[OWEN_LINE];

        setHoverbikeInteractable(line >= 2);

        if (line >= 2)
        {
            if (owen != null)
                owen.gameObject.SetActive(false);
            if (LocationDiscoveryManager.instance != null)
                LocationDiscoveryManager.instance.discoverLocation(OWENS_FARM_LOCATION);
        }
        else if (line == 1)
        {
            parkOwenAtMeetPoint(); // stable checkpoint: the player talks to him with Interact
        }
    }

    // EVENTS

    // Beat Trigger in the scene.
    public void playSentinelIntro()
    {
        if (beatMatrix[INTRO_LINE] != 0 || introRunning)
            return;

        if (sentinel == null || sentinelSpawnPoint == null || sentinelIntroCinematic == null
            || sentinel.paceTargets == null || sentinel.paceTargets.Length == 0)
        {
            Debug.LogWarning("ZephyrAct1BeatManager: Sentinel intro is missing a reference; activating the Sentinel without the cutscene.", this);
            if (sentinel != null)
                sentinel.gameObject.SetActive(true);
            setBeat(INTRO_LINE, 1);
            SaveManager.instance.saveSceneData();
            return;
        }

        introRunning = true;
        sentinelArrived = false;
        cinematicDone = false;
        revealStarted = false;

        PlayerController.instance.freezeChar(true);
        playerFrozen = true;

        sentinelIntroCinematic.OnCinematicTargetReached.AddListener(onCinematicTargetReached);
        sentinelIntroCinematic.Play();
        introRoutine = StartCoroutine(introTimeoutRoutine());
    }

    private void onCinematicTargetReached(int targetIndex)
    {
        if (!introRunning || revealStarted || targetIndex != revealTargetIndex)
            return;

        revealStarted = true;
        StartCoroutine(revealAndRunSentinel());
    }

    private IEnumerator revealAndRunSentinel()
    {
        sentinel.gameObject.SetActive(true);
        yield return null; // Enemy.Start() snaps pacers to paceTargets[0]; it has run by now

        if (!introRunning)
            yield break;

        Vector3 spawn = sentinelSpawnPoint.position;
        sentinel.transform.position = spawn;
        Rigidbody2D body = sentinel.GetComponent<Rigidbody2D>();
        if (body != null)
            body.position = spawn;

        sentinel.moveOneShot(sentinel.paceTargets[0], sentinelRunSpeedModifier, onSentinelArrived);
    }

    private void onSentinelArrived()
    {
        if (!introRunning)
            return;

        sentinel.resumePacing(0);
        sentinelArrived = true;
        tryFinishIntro();
    }

    // Wired to the cinematic's OnCinematicFinished (after CanvasMaster's HandleCinematicComplete / reEnableHUD).
    public void onSentinelIntroCinematicFinished()
    {
        if (!introRunning)
            return;

        cinematicDone = true;
        tryFinishIntro();
    }

    // The player is only released once the camera is back AND the Sentinel has stopped its scripted run.
    private void tryFinishIntro()
    {
        if (sentinelArrived && cinematicDone)
            finishIntro();
    }

    private IEnumerator introTimeoutRoutine()
    {
        yield return new WaitForSecondsRealtime(introTimeout); // real time: still fires if timeScale is paused
        introRoutine = null;

        if (!introRunning)
            yield break;

        Debug.LogWarning("ZephyrAct1BeatManager: Sentinel intro timed out; forcing it to end.", this);

        if (sentinel != null)
        {
            if (!revealStarted)
                sentinel.gameObject.SetActive(true); // never revealed: just let it start patrolling from its own Start
            else
                sentinel.resumePacing(0); // also cancels a scripted run that never arrived
        }
        sentinelArrived = true;

        if (sentinelIntroCinematic != null && sentinelIntroCinematic.IsPlaying)
            sentinelIntroCinematic.Stop(); // its finished event routes back through tryFinishIntro
        else
        {
            cinematicDone = true;
            tryFinishIntro();
        }
    }

    // Idempotent: the freeze is released exactly once however many paths reach here.
    private void finishIntro()
    {
        if (!introRunning)
            return;

        endIntro();

        setBeat(INTRO_LINE, 1);
        SaveManager.instance.saveSceneData();
    }

    // Teardown without committing the beat: the intro replays next time.
    private void abortIntro()
    {
        if (!introRunning)
            return;

        endIntro();

        if (sentinelIntroCinematic != null && sentinelIntroCinematic.IsPlaying)
            sentinelIntroCinematic.Stop();
        if (CanvasMaster.instance != null)
        {
            // Stop()'s finished event may never run during teardown, so restore its effects directly.
            CanvasMaster.instance.HandleCinematicComplete();
            CanvasMaster.instance.reEnableHUD();
        }
    }

    private void endIntro()
    {
        introRunning = false;

        if (introRoutine != null)
        {
            StopCoroutine(introRoutine);
            introRoutine = null;
        }

        if (sentinelIntroCinematic != null)
            sentinelIntroCinematic.OnCinematicTargetReached.RemoveListener(onCinematicTargetReached);

        if (playerFrozen)
        {
            playerFrozen = false;
            if (PlayerController.instance != null)
                PlayerController.instance.freezeChar(false);
        }
    }
    // ---------------------------------------------------------------- Owen rescue

    // Beat Trigger ("owen help trigger") entry point.
    public void beginOwenRescue()
    {
        if (beatMatrix[OWEN_LINE] != 0 || rescueRunning)
            return;

        if (owen == null || owenSpawnPoint == null || owenMeetPoint == null || owenWalkTrigger == null
            || owenDialogue == null || owenCinematic == null
            || GameEvents.current == null || EventManager.instance == null)
        {
            Debug.LogWarning("ZephyrAct1BeatManager: Owen rescue is missing a reference; not starting it.", this);
            return;
        }

        // Storm first: infestationBegin isn't idempotent (and a throwing listener must not leave a committed-but-unsaved beat).
        if (!EventManager.instance.isTempestActive())
            GameEvents.current.infestationBegin();

        setBeat(OWEN_LINE, 1);
        SaveManager.instance.saveSceneData();

        rescueRunning = true;
        owenArrived = false;
        rescueRoutine = StartCoroutine(owenRescueRoutine());
    }

    private bool owenRescueRefsAlive()
    {
        return owen != null && owenSpawnPoint != null && owenWalkTrigger != null && owenDialogue != null
            && PlayerController.instance != null;
    }

    private IEnumerator owenRescueRoutine()
    {
        yield return new WaitForSeconds(owenArrivalDelay);

        if (!rescueRunning || !owenRescueRefsAlive())
        {
            abortRescue();
            yield break;
        }

        PlayerController.instance.freezeChar(true);
        rescuePlayerFrozen = true;

        owen.stopFollowingPlayer();
        owen.baseSpeed = owenRunSpeed;
        owen.transform.position = owenSpawnPoint.position;
        owen.gameObject.SetActive(true);
        yield return null; // let the NPC finish Start() before pathing

        if (!rescueRunning || !owenRescueRefsAlive())
        {
            abortRescue();
            yield break;
        }

        owenDialogue.SetActive(false);
        owenWalkTrigger.SetActive(true);
        owen.startMoving(PlayerController.instance.transform.position); // the player is frozen, so this stays valid
        if (owenCinematic != null)
            owenCinematic.Play();

        float elapsed = 0f;
        while (!owenArrived && elapsed < owenRescueTimeout)
        {
            yield return null;
            elapsed += Time.unscaledDeltaTime;

            if (!rescueRunning || !owenRescueRefsAlive())
            {
                abortRescue();
                yield break;
            }
        }

        if (owenArrived)
        {
            // The pickup conversation is starting. finishOwenRescue() (its last entry) ends the beat; if the
            // conversation never starts or ends early, don't hold the freeze forever: release it and leave
            // Owen as an Interact-able NPC at the checkpoint (the beat stays at 1).
            float startWait = 0f;
            while (!DialogueManager.isConversationActive && startWait < 5f)
            {
                yield return null;
                startWait += Time.unscaledDeltaTime;
            }
            while (DialogueManager.isConversationActive)
                yield return null;

            if (!rescueRunning || !owenRescueRefsAlive())
            {
                abortRescue();
                yield break;
            }

            rescueRoutine = null;
            Debug.LogWarning("ZephyrAct1BeatManager: pickup conversation ended without finishing the rescue; leaving Owen to talk to.", this);
            releaseRescueFreeze();
            rescueRunning = false;
            parkOwenAtMeetPoint();
            yield break;
        }

        rescueRoutine = null;

        // Owen never reached the player: don't grant the reward, park him as an Interact-able NPC instead.
        Debug.LogWarning("ZephyrAct1BeatManager: Owen didn't reach the player in time; parking him at the meet point.", this);
        stopOwenCinematic();
        releaseRescueFreeze();
        rescueRunning = false;
        parkOwenAtMeetPoint();
    }

    // Wired as the second call on the walk trigger's beatTrigger (the first enables the pickup conversation).
    public void onOwenReachedPlayer()
    {
        if (!rescueRunning || owenArrived)
            return;

        owenArrived = true;
        if (owen != null)
            owen.overrideStopMoving();
        stopOwenCinematic();
    }

    // Called by the last entry of "Zephyr/Act 1/Owen/Hoverbike Pickup" (Lua finishZephyrOwenRescue), whether Owen ran
    // to the player or was talked to at the meet point.
    public void finishOwenRescue()
    {
        if (beatMatrix[OWEN_LINE] != 1)
            return;

        rescueRunning = false;
        owenArrived = true;
        if (rescueRoutine != null)
        {
            StopCoroutine(rescueRoutine);
            rescueRoutine = null;
        }
        stopOwenCinematic();
        releaseRescueFreeze();

        setBeat(OWEN_LINE, 2);
        if (LocationDiscoveryManager.instance != null)
            LocationDiscoveryManager.instance.discoverLocation(OWENS_FARM_LOCATION);
        setHoverbikeInteractable(true);
        SaveManager.instance.saveSceneData();

        StartCoroutine(hideOwenAfterConversation());
    }

    private IEnumerator hideOwenAfterConversation()
    {
        yield return null;
        while (DialogueManager.isConversationActive)
            yield return null;

        if (owen != null)
            owen.gameObject.SetActive(false);
    }

    // Teardown without committing anything: the beat stays at 1 and a reload restores the Owen-waiting checkpoint.
    private void abortRescue()
    {
        if (!rescueRunning)
            return;

        rescueRunning = false;
        if (rescueRoutine != null)
        {
            StopCoroutine(rescueRoutine);
            rescueRoutine = null;
        }

        releaseRescueFreeze();

        if (owenCinematic != null && owenCinematic.IsPlaying)
        {
            owenCinematic.Stop();
            if (CanvasMaster.instance != null)
            {
                // Stop()'s finished event may never run during teardown, so restore its effects directly.
                CanvasMaster.instance.HandleCinematicComplete();
                CanvasMaster.instance.reEnableHUD();
            }
        }
    }

    private void stopOwenCinematic()
    {
        if (owenCinematic != null && owenCinematic.IsPlaying)
            owenCinematic.Stop(); // its finished event restores the HUD
    }

    private void releaseRescueFreeze()
    {
        if (!rescuePlayerFrozen)
            return;

        rescuePlayerFrozen = false;
        if (PlayerController.instance != null)
            PlayerController.instance.freezeChar(false);
    }

    // The stable "Owen is here and wants to talk" state: used by the load restore and by the run timeout.
    private void parkOwenAtMeetPoint()
    {
        if (owen == null)
            return;

        if (owenWalkTrigger != null)
            owenWalkTrigger.SetActive(false);
        if (owenDialogue != null)
            owenDialogue.SetActive(false);

        if (owen.gameObject.activeSelf)
            owen.overrideStopMoving();

        if (owenMeetPoint != null)
        {
            owen.transform.position = owenMeetPoint.position;
            Rigidbody2D body = owen.GetComponent<Rigidbody2D>();
            if (body != null)
                body.position = owenMeetPoint.position; // physics body would otherwise keep the run location
        }
        owen.gameObject.SetActive(true);
    }

    private void setHoverbikeInteractable(bool interactable)
    {
        if (hoverbikeTrigger != null)
            hoverbikeTrigger.enabled = interactable; // never touch isTrigger itself
    }
}
