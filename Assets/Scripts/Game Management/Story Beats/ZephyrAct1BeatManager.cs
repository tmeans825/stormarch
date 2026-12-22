using System.Collections;
using UnityEngine;
using PixelCrushers.DialogueSystem;
using Com.LuisPedroFonseca.ProCamera2D;

/// <summary>
/// Beat manager for Act1_Zephyr (the wreck): the Sentinel intro cutscene, the Kipling rescue and the Owen storm rescue.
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
    //   1 => the storm has been started, but the pickup conversation isn't finished (committed + saved at the
    //        start). Dying or reloading from here hides Owen, and the trigger runs the rescue again
    //   2 => Owen met the player: Owen's Farm is a travel destination and the hoverbike is usable
    private const int OWEN_LINE = 1;
    // Beat line 2 - Kipling rescue (the Wolvolins, then the Burrower + Sentinel, guarding him)
    //   0 => fight not cleared
    //   1 => fight cleared, conversation not finished. Committed immediately because the enemies respawn on
    //        rest/death. He is across water, so nothing else can start the conversation: it is (re)started
    //        from Update whenever the player is free, including after a reload
    //   2 => rescued: the player has Kipling
    private const int KIPLING_LINE = 2;
    private const int BEAT_LINE_COUNT = 3;
    private const string KIPLING_CONVERSATION = "Zephyr/Kipling/Kipling Found";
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
    [ES3NonSerializable] public Transform owenMeetPoint; // where Owen waits to be talked to if his run fails
    [ES3NonSerializable] public GameObject owenWalkTrigger; // child of Owen: arrival circle that starts the pickup conversation
    [ES3NonSerializable] public GameObject owenDialogue; // child of Owen: DialogueSystemTrigger (OnEnable) started by the walk trigger
    [ES3NonSerializable] public ProCamera2DCinematics owenCinematic;
    [ES3NonSerializable] public Collider2D hoverbikeTrigger; // the hoverbike's isTrigger collider; disabled = not interactable
    [Tooltip("Seconds between the storm starting and Owen appearing")]
    [ES3NonSerializable] public float owenArrivalDelay = 6f;
    [ES3NonSerializable] public float owenRunSpeed = 12f;
    [Tooltip("If Owen hasn't reached the player this many real seconds after the run starts, he is parked at the meet point instead")]
    [ES3NonSerializable] public float owenRescueTimeout = 25f;

    [Header("Kipling rescue")]
    [ES3NonSerializable] public NonCombatChar kipling; // the rescue-able NPC; swapped for the deployable Kipling afterwards
    [ES3NonSerializable] public Enemy[] kiplingWolvolins; // wave 1
    [ES3NonSerializable] public Enemy kiplingBurrower; // wave 2, waits off-map until aggroed
    [ES3NonSerializable] public Enemy kiplingSentinel; // wave 2, starts inactive
    [ES3NonSerializable] public GameObject kiplingWaveTwoTrigger; // one-shot unaggro trigger that starts wave 2
    [Tooltip("Seconds between the last enemy dying and the conversation starting")]
    [ES3NonSerializable] public float kiplingStartDelay = 0.75f;
    [Tooltip("Same, after a reload (lets the scene fade in first)")]
    [ES3NonSerializable] public float kiplingReloadStartDelay = 1.5f;
    [Tooltip("If wave 2 was left unfinished, it is called back when the player is this close to Kipling")]
    [ES3NonSerializable] public float kiplingArenaRadius = 35f;
    [Tooltip("...and has been out of combat for this many seconds")]
    [ES3NonSerializable] public float kiplingWaveTwoRecallDelay = 5f;

    [Header("Rain")]
    [Tooltip("Rain before Kipling is rescued, as a fraction of the infestation's rain")]
    [Range(0f, 1f)]
    [ES3NonSerializable] public float rainBeforeKipling = 0.2f;
    [Tooltip("Rain once Kipling is rescued, as a fraction of the infestation's rain")]
    [Range(0f, 1f)]
    [ES3NonSerializable] public float rainAfterKipling = 0.5f;
    [Tooltip("Seconds the rain takes to pick up when Kipling is rescued")]
    [ES3NonSerializable] public float rainPickUpDuration = 10f;

    private const float KIPLING_RETRY_DELAY = 3f;
    private float kiplingStartTimer = 0f;
    private float waveTwoRecallTimer = 0f;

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

        GameEvents.current.onPlayerDeath += handlePlayerDeath;
        deathSubscribed = true;
    }

    private void unsubscribeFromDeath()
    {
        if (!deathSubscribed || GameEvents.current == null)
            return;

        GameEvents.current.onPlayerDeath -= handlePlayerDeath;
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
        ensureBeatLines(BEAT_LINE_COUNT);

        // Skip-story dev override: treat the intro as played and the Owen rescue as done.
        if (shouldSkipBeats())
        {
            beatMatrix[INTRO_LINE] = 1;
            beatMatrix[OWEN_LINE] = 2;
            beatMatrix[KIPLING_LINE] = 2;
            if (!PlayerController.instance.hasKipling)
                PlayerController.instance.hasKiplingAccess(true);
        }

        // This manager is DontDestroyOnLoad, so scene refs can be dead if we're loading another scene.
        if (beatMatrix[INTRO_LINE] >= 1 && sentinel != null && !sentinel.isDead) // a killed Sentinel stays dead
            sentinel.gameObject.SetActive(true); // paces from its own Start; no cinematic here

        restoreOwenRescue();
        restoreKiplingRescue();
        updateAmbientRain(0f); // after the Kipling restore, which can advance his beat
    }

    // The infestation overrides this with its full rain while it is active, and returns to it when it ends.
    private void updateAmbientRain(float fadeDuration)
    {
        float rain = beatMatrix[KIPLING_LINE] >= 2 ? rainAfterKipling : rainBeforeKipling;
        LightWeatherManager.instance.setAmbientRain(rain, fadeDuration);
    }

    private void restoreKiplingRescue()
    {
        // Saves from before this beat line existed.
        if (beatMatrix[KIPLING_LINE] < 2 && PlayerController.instance.hasKipling)
            beatMatrix[KIPLING_LINE] = 2;

        waveTwoRecallTimer = 0f;
        kiplingStartTimer = kiplingReloadStartDelay;

        if (beatMatrix[KIPLING_LINE] >= 2 && kipling != null)
            kipling.gameObject.SetActive(false);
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
        else if (owen != null)
        {
            owen.gameObject.SetActive(false); // not met yet: "owen help trigger" sends him in (again)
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

        sentinelIntroCinematic.Play();
        introRoutine = StartCoroutine(spawnAndRunSentinel());
    }

    private IEnumerator spawnAndRunSentinel()
    {
        sentinel.gameObject.SetActive(true);
        yield return null; // Enemy.Start() snaps pacers to paceTargets[0]; let it finish before repositioning

        if (!introRunning)
            yield break;

        Vector3 spawn = sentinelSpawnPoint.position;
        sentinel.transform.position = spawn;
        Rigidbody2D body = sentinel.GetComponent<Rigidbody2D>();
        if (body != null)
            body.position = spawn;

        sentinel.moveOneShot(sentinel.paceTargets[0], sentinelRunSpeedModifier, onSentinelArrived);

        // Safety net: never leave the player frozen. A normal arrival ends the intro, and endIntro() stops this routine.
        yield return new WaitForSecondsRealtime(introTimeout);
        introRoutine = null;

        if (!introRunning)
            yield break;

        Debug.LogWarning("ZephyrAct1BeatManager: Sentinel intro timed out; forcing it to end.", this);
        sentinel.resumePacing(0); // also cancels a scripted run that never arrived
        sentinelArrived = true;

        if (sentinelIntroCinematic != null && sentinelIntroCinematic.IsPlaying)
            sentinelIntroCinematic.Stop(); // its finished event routes back through tryFinishIntro
        else
        {
            cinematicDone = true;
            tryFinishIntro();
        }
    }

    private void onSentinelArrived()
    {
        if (!introRunning)
            return;

        sentinelArrived = true; // moveOneShot already handed the Sentinel back to its pace route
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

        if (playerFrozen)
        {
            playerFrozen = false;
            if (PlayerController.instance != null)
                PlayerController.instance.freezeChar(false);
        }
    }
    // ---------------------------------------------------------------- Kipling rescue

    private void Update()
    {
        // This manager is DontDestroyOnLoad: kipling is null once his scene is gone.
        if (!LevelLoader.sceneDataReady || kipling == null || beatMatrix == null || beatMatrix.Length <= KIPLING_LINE
            || GameEvents.current == null || PlayerController.instance == null || PlayerController.instance.isDead)
            return;

        if (beatMatrix[KIPLING_LINE] == 0)
            updateKiplingFight();
        else if (beatMatrix[KIPLING_LINE] == 1)
            tryStartKiplingConversation();
    }

    private void updateKiplingFight()
    {
        // Out of combat isn't enough on its own: escaping, or wave 2 not having noticed the player yet, also ends combat.
        if (GameEvents.current.enemiesInCombat > 0 || !areWolvolinsDead())
        {
            waveTwoRecallTimer = 0f;
            if (GameEvents.current.enemiesInCombat == 0)
                stowWaveTwo();
            return;
        }

        if (isEnemyDead(kiplingBurrower) && isEnemyDead(kiplingSentinel))
        {
            setBeat(KIPLING_LINE, 1);
            kiplingStartTimer = kiplingStartDelay;
            if (!PlayerController.instance.isBleeding) // same rule as DialogueAutosaver
                SaveManager.instance.saveSceneData();
            return;
        }

        recallWaveTwoIfStranded();
    }

    // Dying or resting after wave 2 began revives the Wolvolins but leaves the Sentinel out beside them. Put it away
    // until they are dead again; recallWaveTwoIfStranded brings it back. (The Burrower already went home off-map.)
    private void stowWaveTwo()
    {
        if (isWaveTwoTriggerSpent() && kiplingSentinel != null && !kiplingSentinel.isDead && kiplingSentinel.gameObject.activeSelf)
            kiplingSentinel.gameObject.SetActive(false);
    }

    // Only meaningful once wave 1 has begun: before that the trigger is inactive because it isn't armed yet.
    private bool isWaveTwoTriggerSpent()
    {
        return kiplingWaveTwoTrigger != null && !kiplingWaveTwoTrigger.activeSelf;
    }

    // Escaping or dying sends the Burrower back off-map after its one-shot trigger is spent, and the river leaves
    // the player no other way to reach Kipling. Bring wave 2 back once the player returns.
    private void recallWaveTwoIfStranded()
    {
        bool playerNear = Vector2.Distance(PlayerController.instance.transform.position, kipling.transform.position) <= kiplingArenaRadius;
        if (!isWaveTwoTriggerSpent() || !playerNear)
        {
            waveTwoRecallTimer = 0f;
            return;
        }

        waveTwoRecallTimer += Time.deltaTime;
        if (waveTwoRecallTimer < kiplingWaveTwoRecallDelay)
            return;

        waveTwoRecallTimer = 0f;
        if (kiplingSentinel != null && !kiplingSentinel.isDead)
        {
            kiplingSentinel.gameObject.SetActive(true);
            kiplingSentinel.aggro();
        }
        if (kiplingBurrower != null && !kiplingBurrower.isDead)
            kiplingBurrower.aggro();
    }

    private bool areWolvolinsDead()
    {
        if (kiplingWolvolins == null || kiplingWolvolins.Length == 0)
            return false;

        for (int i = 0; i < kiplingWolvolins.Length; i++)
        {
            if (!isEnemyDead(kiplingWolvolins[i]))
                return false;
        }
        return true;
    }

    private bool isEnemyDead(Enemy enemy)
    {
        return enemy != null && enemy.isDead;
    }

    private void tryStartKiplingConversation()
    {
        PlayerController player = PlayerController.instance;
        if (player.frozen || DialogueManager.isConversationActive) // menus, cutscenes, other conversations
            return;

        kiplingStartTimer -= Time.deltaTime;

        // Freezing mid-slide would leave the player running in place, so wait for the slide to finish.
        if (kiplingStartTimer > 0f || player.isSliding || GameEvents.current.enemiesInCombat > 0
            || introRunning || rescueRunning
            || (CanvasMaster.instance != null && CanvasMaster.instance.isCutscenePlaying))
            return;

        kiplingStartTimer = KIPLING_RETRY_DELAY; // only matters if the conversation fails to start or ends early
        DialogueManager.StartConversation(KIPLING_CONVERSATION, player.transform, kipling.transform);
    }

    // Dialogue scene event on the last line of "Kipling Found".
    public void completeKiplingRescue()
    {
        if (beatMatrix[KIPLING_LINE] >= 2)
            return;

        // Granted now so the autosave at the end of the conversation has both; he visibly joins once it closes.
        PlayerController.instance.hasKipling = true;
        setBeat(KIPLING_LINE, 2);
        updateAmbientRain(rainPickUpDuration);
        StartCoroutine(joinKiplingAfterConversation());
    }

    private IEnumerator joinKiplingAfterConversation()
    {
        yield return null;
        while (DialogueManager.isConversationActive)
            yield return null;

        if (kipling == null || PlayerController.instance == null)
            yield break;

        Vector3 start = kipling.transform.position;
        kipling.gameObject.SetActive(false);
        PlayerController.instance.GetComponent<KiplingController>().joinFromWorld(start);

        // DialogueAutosaver skips its save while the player is bleeding, so make it up once that ends.
        if (!PlayerController.instance.isBleeding)
            yield break;

        while (PlayerController.instance != null
            && (PlayerController.instance.isBleeding || GameEvents.current.enemiesInCombat > 0))
            yield return null;

        if (kipling != null && PlayerController.instance != null && !PlayerController.instance.isDead)
            SaveManager.instance.saveSceneData();
    }

    // ---------------------------------------------------------------- Owen rescue

    // Beat Trigger ("owen help trigger") entry point. The trigger never deactivates, so a rescue cut short by
    // death or a reload (beat still 1) starts over the next time the player enters it.
    public void beginOwenRescue()
    {
        if (beatMatrix[OWEN_LINE] >= 2 || rescueRunning || PlayerController.instance.isDead)
            return;

        if (owen == null || owenSpawnPoint == null || owenMeetPoint == null || owenWalkTrigger == null
            || owenDialogue == null || owenCinematic == null
            || GameEvents.current == null || EventManager.instance == null)
        {
            Debug.LogWarning("ZephyrAct1BeatManager: Owen rescue is missing a reference; not starting it.", this);
            return;
        }

        if (owen.gameObject.activeSelf) // his run failed and he is waiting at the meet point
            return;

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
        // Dying mid-conversation counts as not having met him: the rescue starts over after the respawn.
        if (beatMatrix[OWEN_LINE] != 1 || PlayerController.instance.isDead)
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

    private void handlePlayerDeath()
    {
        // Only active during his run. Stop him so he can't reach the body and start talking during the death fade.
        if (rescueRunning && owen != null && owenWalkTrigger != null && owenWalkTrigger.activeSelf)
        {
            owenWalkTrigger.SetActive(false);
            owen.overrideStopMoving();
        }

        abortRescue();
    }

    // Teardown without committing anything: the beat stays at 1, so the trigger runs the rescue again after a reload.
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

    // The stable "Owen is here and wants to talk" state: used when his run times out or the conversation ends early.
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
